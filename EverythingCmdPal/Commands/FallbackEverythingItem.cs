using EverythingCmdPal.Helpers;
using EverythingCmdPal.Properties;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EverythingCmdPal.Commands;

// Home-page (fallback) search. Besides the "Search Everything for ..." row, it
// publishes up to SettingsManager.MaxHomeRows file rows, so files show up
// directly on the CmdPal home page like PowerToys Run's global results.
// The rows are created once (CmdPal reads the fallback list only when the
// provider loads); unused rows keep an empty title, which hides them.
internal sealed partial class FallbackSearchController : IDisposable
{
    private sealed record Request(string Query, SearchSettings Settings);
    private sealed record Probe(string Query, List<Result>? Results, SearchSettings Settings,
        bool HasResults, string? Diagnostic = null);
    private readonly FallbackShowMoreItem _showMoreItem;
    private readonly FallbackFileItem[] _fileItems;
    private readonly CommandHandler _commandHandler = new();
    private readonly LatestQueryWorker<Request, Probe> _worker;
    private readonly object _sync = new();
    private Probe _probe;
    private string _query = string.Empty;
    private SearchSettings _lastSettings = Query.Settings.Current;
    private bool _disposed;

    internal FallbackSearchController()
    {
        _probe = new(string.Empty, null, _lastSettings, false);
        _fileItems = [.. Enumerable.Range(0, (int)SettingsManager.MaxHomeRows).Select(i => new FallbackFileItem(this, i))];
        _showMoreItem = new(this);
        _worker = new(ProbeAsync, probe => Volatile.Write(ref _probe, probe),
            probe => Query.DisposeResults(probe.Results),
            Publish, ex => ExtensionHost.LogMessage($"ECP: Fallback search failed: {ex}"));
        Query.Settings.Changed += OnSettingsChanged;
    }

    internal IFallbackCommandItem[] FallbackItems => [.. _fileItems, _showMoreItem];

    internal void OnUpdateQuery(string query)
    {
        lock (_sync)
        {
            if (_disposed) return;
            // CmdPal calls UpdateQuery on every fallback row; search once per text.
            if (query == _query) return;
            _query = query;
            // Empty queries also invalidate in-flight work. Clearing the item
            // directly allows an older search to make it visible again.
            _worker.Submit(new(query, Query.Settings.Current));
        }
    }

    private static async Task<Probe> ProbeAsync(Request request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Query)) return new(request.Query, null, request.Settings, false);
        uint rows = request.Settings.HomeRows;
        // rows == 0 keeps upstream behaviour: a cheap existence probe only.
        var response = await Query.Search(request.Query, request.Settings, token,
            maxResults: (int)Math.Max(rows, 1), loadThumbnails: rows > 0);
        // Keep an unavailable search discoverable: opening it shows the real
        // indexing/IPC error instead of making the extension silently vanish.
        bool hasResults = response.Results is null or { Count: > 0 };
        string? diagnostic = response.Results is null
            ? response.ErrorMessage ?? "Everything is unavailable. Open to view the error." : null;
        if (rows == 0)
        {
            Query.DisposeResults(response.Results);
            return new(request.Query, null, request.Settings, hasResults, diagnostic);
        }
        return new(request.Query, response.Results, request.Settings, hasResults, diagnostic);
    }

    private void Publish()
    {
        var probe = Volatile.Read(ref _probe);
        var results = probe.Results;
        for (int i = 0; i < _fileItems.Length; i++)
        {
            if (results is not null && i < results.Count && i < probe.Settings.HomeRows)
            {
                var r = results[i];
                _fileItems[i].SetResult(r, _commandHandler.LoadCommands(r.FullName, r.IsFolder, null, probe.Settings));
            }
            else
            {
                _fileItems[i].ClearResult();
            }
        }
        if (probe.HasResults) _showMoreItem.SetQuery(probe.Query, probe.Diagnostic);
        else _showMoreItem.ClearResult();
        // Replaced results are not disposed here: published icon streams follow
        // their WinRT reference lifetime (see ResultsPage.NotifyResultsChanged).
    }

    private void OnSettingsChanged(object? sender, EventArgs args)
    {
        lock (_sync)
        {
            var current = Query.Settings.Current;
            bool requiresSearch = current.RequiresNewSearchComparedTo(_lastSettings);
            _lastSettings = current;
            if (!_disposed && requiresSearch) _worker.Submit(new(_query, current));
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            Query.Settings.Changed -= OnSettingsChanged;
            _worker.Dispose();
        }
        _ = _worker.Completion.ContinueWith(_ => _showMoreItem.Dispose(), TaskScheduler.Default);
        GC.SuppressFinalize(this);
    }
}

// One file row on the CmdPal home page.
internal sealed partial class FallbackFileItem : FallbackCommandItem
{
    private static readonly NoOpCommand _noOp = new();
    private readonly FallbackSearchController _controller;

    internal FallbackFileItem(FallbackSearchController controller, int index)
        : base(_noOp, $"Everything result {index + 1}", $"com.everything.fallback.file.{index}")
    {
        _controller = controller;
        Title = string.Empty;
        Subtitle = string.Empty;
        Icon = Query.DefaultIcon;
    }

    public override void UpdateQuery(string query) => _controller.OnUpdateQuery(query);

    internal void SetResult(Result r, IContextItem[] moreCommands)
    {
        Command = new OpenCommand(r.FullName, r.IsFolder);
        MoreCommands = moreCommands;
        Icon = r.Icon;
        Subtitle = r.FilePath;
        Title = r.FileName;
    }

    internal void ClearResult()
    {
        Title = string.Empty;
        Subtitle = string.Empty;
        Command = _noOp;
        MoreCommands = [];
    }
}

internal sealed partial class FallbackShowMoreItem : FallbackCommandItem, IDisposable
{
    private static readonly NoOpCommand _noOp = new();
    private readonly FallbackSearchController _controller;
    private readonly ResultsPage _resultsPage = new();

    internal FallbackShowMoreItem(FallbackSearchController controller)
        : base(_noOp, Resources.top_level_subtitle, "com.everything.fallback.more")
    {
        _controller = controller;
        Title = string.Empty;
        Subtitle = string.Empty;
        Icon = Query.DefaultIcon;
    }

    public override void UpdateQuery(string query) => _controller.OnUpdateQuery(query);

    internal void SetQuery(string query, string? diagnostic = null)
    {
        _resultsPage.StageQuery(query);
        Title = $"Search Everything for \"{query}\"";
        Subtitle = diagnostic ?? Resources.top_level_subtitle;
        Command = _resultsPage;
    }

    internal void ClearResult()
    {
        Title = string.Empty;
        Subtitle = string.Empty;
        Command = _noOp;
    }

    public void Dispose()
    {
        _resultsPage.Dispose();
        GC.SuppressFinalize(this);
    }
}
