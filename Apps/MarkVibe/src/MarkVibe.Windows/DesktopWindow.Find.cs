/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; unified native document search panel
 * Human guidance: keep search beside the document and open it from the rail
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

public sealed partial class DesktopWindow
{
    private bool _findPaneOpen;
    private bool _updatingFindMatches;
    private DocumentFindExcerpt[] _shownFindMatches = [];

    /// <summary>Toggles the single search panel from the rail.</summary>
    private void ToggleFind(object sender, RoutedEventArgs args)
    {
        if (!_loaded || _syncingNavigatorToggles)
        {
            return;
        }
        if (_findPaneOpen)
        {
            _ = RunAsync(_ => CloseFindAsync(restoreFocus: true));
        }
        else
        {
            ShowFind();
        }
    }

    /// <summary>Opens or refocuses search for a renderer selection or the current document.</summary>
    private void ShowFind(FileMenuTarget? target = null) => _ = RunAsync(token => ShowFindAsync(target, token));

    /// <summary>Uses the visible document renderer and keeps any repeated shortcut within the same search.</summary>
    private async Task ShowFindAsync(FileMenuTarget? target, CancellationToken token)
    {
        if (_model.Workspace is not { Document: { } document } workspace)
        {
            SyncNavigatorToggles();
            return;
        }
        if (_model.View == "map")
        {
            await SetViewAsync("read", token);
            if (_model.Workspace != workspace || _model.Document?.Path != document.Path || _model.View != "read")
            {
                SyncNavigatorToggles();
                return;
            }
        }

        CloseNavigator();
        if (IsCompactWorkspace && _model.Layout.AiOpen)
        {
            await SetAssistantOpenAsync(false, token);
        }
        if (_model.Workspace != workspace || _model.Document != document || !_documentFind.TryOpen(target, out var searchAgain))
        {
            SyncNavigatorToggles();
            return;
        }
        _findPaneOpen = true;
        ApplyGeometry();

        if (target?.SelectedText is { Length: > 0 and <= 256 } selection &&
            !selection.Contains('\n') && FindQuery.Text != selection)
        {
            FindQuery.Text = selection;
        }
        else if (searchAgain)
        {
            _ = RunAsync(cancellation => SearchAsync(cancellation));
        }
        FindQuery.Focus(FocusState.Programmatic);
        FindQuery.SelectAll();
    }

    /// <summary>Collapses stale results immediately and debounces the renderer request while typing.</summary>
    private async void FindQueryChanged(object sender, TextChangedEventArgs args)
    {
        var query = FindQuery.Text;
        if (!_documentFind.SetQuery(query))
        {
            return;
        }

        await RunAsync(token => SearchAsync(token, debounce: query.Length > 0));
    }

    /// <summary>Moves to the next occurrence, or the previous one with Shift.</summary>
    private async void FindKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter)
        {
            return;
        }

        args.Handled = true;
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        await RunAsync(token => MoveFindAsync(shift ? -1 : 1, token));
    }

    /// <summary>Moves to the previous match from the panel.</summary>
    private async void FindPrevious(object sender, RoutedEventArgs args) => await RunAsync(token => MoveFindAsync(-1, token));

    /// <summary>Moves to the next match from the panel.</summary>
    private async void FindNext(object sender, RoutedEventArgs args) => await RunAsync(token => MoveFindAsync(1, token));

    /// <summary>Lets narrow windows reveal the matched passage while keeping the active query for F3.</summary>
    private async Task MoveFindAsync(int direction, CancellationToken token)
    {
        var find = _model.Find;
        if (!find.IsOpen || string.IsNullOrWhiteSpace(find.Query))
        {
            return;
        }

        if (_findPaneOpen && IsCompactWorkspace && find.Total > 0)
        {
            var revision = find.Revision;
            await RevealFindDocumentAsync(token);
            if (find.Revision != revision) { return; }
        }
        var applied = await SearchAsync(token, direction: direction);
        if (applied == find.Revision && _findPaneOpen && IsCompactWorkspace && find.Current > 0)
        {
            await SelectFindMatchAsync(find.Current, token);
        }
    }

    /// <summary>Closes only the compact search surface so results can remain highlighted in the document.</summary>
    private async Task RevealFindDocumentAsync(CancellationToken token)
    {
        if (_model.Layout.AiOpen)
        {
            await SetAssistantOpenAsync(false, token);
        }
        _findPaneOpen = false;
        ApplyGeometry();
        if (_reader?.Control is { } control && DocumentArea.Visibility == Visibility.Visible)
        {
            control.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Dispatches a scoped search request to the document renderer mounted in this window.</summary>
    private Task<int?> SearchAsync(CancellationToken token, bool debounce = false, int direction = 0, int index = 0)
    {
        if (_reader is not { } reader)
        {
            return Task.FromResult<int?>(null);
        }
        return _documentFind.SearchAsync(async (request, operation) =>
        {
            var result = await reader.CallAsync<DocumentFindResult>("document.find", request, operation);
            return ReferenceEquals(_reader, reader) ? result : null;
        }, token, debounce, direction, index);
    }

    /// <summary>Renders one bounded page of excerpts and keeps programmatic selection from invoking a second request.</summary>
    private void DisplayFindMatches(DocumentFindResult result, bool hasQuery)
    {
        _updatingFindMatches = true;
        try
        {
            var excerpts = result.Excerpts ?? [];
            if (!_shownFindMatches.SequenceEqual(excerpts))
            {
                FindResults.Items.Clear();
                foreach (var excerpt in excerpts)
                {
                    var line = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap, MaxLines = 3,
                        TextTrimming = TextTrimming.CharacterEllipsis, FontSize = WindowsThemeResources.Size("UiTextSize14")
                    };
                    line.Inlines.Add(new Run { Text = excerpt.Before });
                    line.Inlines.Add(new Run { Text = excerpt.Match, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    line.Inlines.Add(new Run { Text = excerpt.After });
                    if (!_accessibility.HighContrast)
                    {
                        var highlight = new TextHighlighter
                        {
                            Background = (SolidColorBrush)Application.Current.Resources["FindMatchBackgroundBrush"],
                            Foreground = (SolidColorBrush)Application.Current.Resources["FindMatchForegroundBrush"]
                        };
                        highlight.Ranges.Add(new TextRange { StartIndex = excerpt.Before.Length, Length = excerpt.Match.Length });
                        line.TextHighlighters.Add(highlight);
                    }
                    var content = new StackPanel { Spacing = 3, Margin = new Thickness(2, 8, 0, 8) };
                    content.Children.Add(line);
                    var name = $"{excerpt.Index}. {excerpt.Before}{excerpt.Match}{excerpt.After}";
                    if (!string.IsNullOrEmpty(excerpt.Section))
                    {
                        var section = new TextBlock
                        {
                            Text = excerpt.Section, FontSize = WindowsThemeResources.Size("UiTextSize12"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Opacity = _accessibility.HighContrast ? 1 : .72
                        };
                        content.Children.Add(section);
                        name = $"{name}. {excerpt.Section}";
                    }
                    var row = new Border
                    {
                        Child = content,
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = (Brush)Application.Current.Resources["FocusDividerBrush"]
                    };
                    var item = new ListViewItem
                    {
                        Tag = excerpt.Index, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    AutomationProperties.SetName(item, name);
                    FindResults.Items.Add(item);
                }
                _shownFindMatches = excerpts;
            }

            FindResults.SelectedIndex = Array.FindIndex(excerpts, excerpt => excerpt.Index == result.Current);
            if (_findPaneOpen && FindResults.SelectedItem is { } selected)
            {
                FindResults.ScrollIntoView(selected);
            }
            FindEmpty.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
            FindCount.Text = hasQuery ? result.Total > 0 ? $"{result.Current} / {result.Total}" : T("No matches") : "";
            FindPreviousButton.IsEnabled = FindNextButton.IsEnabled = result.Total > 0;
        }
        finally
        {
            _updatingFindMatches = false;
        }
    }

    /// <summary>Reveals an already selected result again when it is activated.</summary>
    private async void FindMatchClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is ListViewItem { Tag: int index } && index == _model.Find.Current)
        {
            await RunAsync(token => SelectFindMatchAsync(index, token));
        }
    }

    /// <summary>Activates a different match when the user selects it with pointer, keyboard or automation.</summary>
    private async void FindMatchSelected(object sender, SelectionChangedEventArgs args)
    {
        if (!_updatingFindMatches && _model.Find.IsOpen && FindResults.SelectedItem is ListViewItem { Tag: int index } &&
            index != _model.Find.Current)
        {
            await RunAsync(token => SelectFindMatchAsync(index, token));
        }
    }

    /// <summary>Uses the exact match index from the current bounded result set.</summary>
    private async Task SelectFindMatchAsync(int index, CancellationToken token)
    {
        if (_findPaneOpen && IsCompactWorkspace)
        {
            var revision = _model.Find.Revision;
            await RevealFindDocumentAsync(token);
            if (_model.Find.Revision != revision) { return; }
        }
        await SearchAsync(token, index: index);
    }

    /// <summary>Closes search and returns keyboard focus to the rail command.</summary>
    private async void CloseFind(object sender, RoutedEventArgs args) => await RunAsync(_ => CloseFindAsync(restoreFocus: true));

    /// <summary>Ends the search and clears query highlights before moving to a different document or view.</summary>
    private async Task CloseFindAsync(bool restoreFocus = false)
    {
        if (_documentFind.Close() is not { } clear)
        {
            return;
        }
        _findPaneOpen = false;
        FindQuery.Text = "";
        ApplyGeometry();
        if (restoreFocus)
        {
            FindButton.Focus(FocusState.Programmatic);
        }
        if (_reader is { IsReady: true } reader)
        {
            await reader.CallAsync("document.find", clear, _lifetime.Token);
        }
    }
}
