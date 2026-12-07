/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native Pages search, progress and filtered tree projection
 * Human guidance: place a content search under the Pages tab and preserve document navigation
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

public sealed partial class DesktopWindow
{
    /// <summary>Keeps native nodes and folder expansion independent for the full tree and the search results.</summary>
    private sealed class PageTreeState
    {
        public TreeViewNode[] Roots { get; set; } = [];
        public IReadOnlyList<DocumentCard>? Cards { get; set; }
        public Dictionary<string, TreeViewNode> ByPath { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Replaces or clears the active search as soon as the user edits its text.</summary>
    private void PagesSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (_loaded && !_disposed)
        {
            UpdateTree();
        }
    }

    /// <summary>Drops the previous workspace query when a new workspace becomes authoritative.</summary>
    private void ResetPageSearch()
    {
        _pageSearch.SetQuery(null);
        if (PagesSearchBox.Text.Length != 0)
        {
            PagesSearchBox.Text = "";
        }
    }

    /// <summary>Mirrors the active tab and search box into the scoped workspace search.</summary>
    private void SyncPageSearch()
    {
        PagesSearchPanel.Visibility = _outline ? Visibility.Collapsed : Visibility.Visible;
        PagesSearchBox.IsEnabled = _model.Workspace is { InventoryReady: true };
        if (_pageSearch.SetQuery(_outline ? null : PagesSearchBox.Text))
        {
            _pageMatchesTree = new();
        }
        UpdatePageSearchStatus();
    }

    /// <summary>Updates the native progress meter and a localized result count including unreadable pages.</summary>
    private void UpdatePageSearchStatus()
    {
        var request = _pageSearch.Current;
        var running = request?.IsRunning == true;
        PagesSearchProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        PagesSearchStatus.Visibility = request == null ? Visibility.Collapsed : Visibility.Visible;
        if (request == null)
        {
            return;
        }
        if (running)
        {
            PagesSearchProgress.Maximum = Math.Max(1, request.Total);
            PagesSearchProgress.Value = request.Processed;
            PagesSearchStatus.Text = T("Searching {0} of {1} documents…", request.Processed, request.Total);
            return;
        }
        if (request.Matches is not { } matches)
        {
            PagesSearchStatus.Text = T("Document search failed");
            return;
        }
        var status = matches.Paths.Count == 0 ? T("No matching documents") : T("{0} documents", matches.Paths.Count);
        PagesSearchStatus.Text = matches.Unreadable == 0 ? status : status + " · " + T("{0} unreadable", matches.Unreadable);
    }

    /// <summary>Localizes the visible Pages filter and its accessible names when the shell language changes.</summary>
    private void UpdatePageSearchLabels()
    {
        var label = T("Search document contents");
        ToolTipService.SetToolTip(PagesSearchBox, label);
        AutomationProperties.SetName(PagesSearchBox, label);
        AutomationProperties.SetName(PagesSearchProgress, label);
        UpdatePageSearchStatus();
    }
}
