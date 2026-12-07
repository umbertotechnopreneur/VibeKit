/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native settings form alignment
 * Human guidance: center the visible labels and controls together
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MarkVibe.Windows;

/// <summary>Centers related native form rows using their visible captions and controls.</summary>
internal static class WindowsSettingsFormRow
{
    private const double MinimumSplitWidth = 292;
    private const double ColumnGap = 21;
    private const double PreferredFieldWidth = 270;

    /// <summary>Punctuates a visible localized form label without doubling an existing colon.</summary>
    internal static string Caption(string localizedLabel)
    {
        var label = localizedLabel.TrimEnd();
        if (label.Length == 0)
        {
            return label;
        }
        if (label[^1] is ':' or '：')
        {
            return label.TrimEnd(':', '：') + label[^1];
        }
        return label + ":";
    }

    /// <summary>Sets the visible caption and its localized name for assistive technology.</summary>
    internal static void SetCaption(TextBlock caption, string localizedLabel)
    {
        caption.Text = Caption(localizedLabel);
        AutomationProperties.SetName(caption, localizedLabel);
    }

    /// <summary>Shares columns across the visible rows of one form, including rows in nested sections.</summary>
    internal static FrameworkElement Center(Panel content, double preferredFieldWidth = PreferredFieldWidth)
    {
        var form = new CenteredForm(content, preferredFieldWidth) { Margin = content.Margin };
        content.Margin = new Thickness(0);
        return form;
    }

    /// <summary>Pairs a right-aligned caption with its native field and retains the themed row divider.</summary>
    internal static Border Create(FrameworkElement label, FrameworkElement field, bool compact = false)
    {
        label.VerticalAlignment = VerticalAlignment.Center;
        field.VerticalAlignment = VerticalAlignment.Center;
        if (field.HorizontalAlignment != HorizontalAlignment.Stretch)
        {
            field.HorizontalAlignment = HorizontalAlignment.Left;
        }
        return new Border
        {
            Style = (Style)Application.Current.Resources["FocusSettingsRowStyle"],
            Padding = new Thickness(0, compact ? 4 : 7, 0, compact ? 4 : 7),
            Child = new FormLine(label, field)
        };
    }

    /// <summary>Measures an entire form before centering its label-to-field extent in the viewport.</summary>
    private sealed class CenteredForm : Panel
    {
        private readonly Panel _content;
        private readonly double _preferredFieldWidth;
        private double _blockWidth;

        /// <summary>Keeps the original section tree so controls, bindings and keyboard order remain native.</summary>
        internal CenteredForm(Panel content, double preferredFieldWidth)
        {
            _content = content;
            _preferredFieldWidth = preferredFieldWidth;
            Children.Add(content);
        }

        /// <summary>Reads the intrinsic widths from each visible row, then measures wrapping at the shared widths.</summary>
        protected override Size MeasureOverride(Size availableSize)
        {
            _content.Measure(availableSize);
            var lines = VisibleLines(_content).ToArray();
            if (lines.Length == 0)
            {
                _blockWidth = _content.DesiredSize.Width;
                return _content.DesiredSize;
            }

            var labelWidth = lines.Max(line => line.NaturalCaptionWidth);
            var fieldWidth = lines.Max(line => line.StretchField ? _preferredFieldWidth : line.NaturalFieldWidth);
            _blockWidth = Math.Min(availableSize.Width, labelWidth + ColumnGap + fieldWidth);
            var stack = availableSize.Width < MinimumSplitWidth;
            if (stack)
            {
                _blockWidth = availableSize.Width;
            }
            else if (labelWidth + ColumnGap + fieldWidth > _blockWidth)
            {
                // A long translated caption wraps before it can crowd out an editable field.
                labelWidth = Math.Min(labelWidth, Math.Max(0, _blockWidth - ColumnGap) * 0.44);
            }
            foreach (var line in lines)
            {
                line.ShareColumn(labelWidth, stack);
            }
            _content.Measure(new Size(_blockWidth, availableSize.Height));
            return new Size(_blockWidth, _content.DesiredSize.Height);
        }

        /// <summary>Splits the spare width evenly between the two outside edges of the visible form.</summary>
        protected override Size ArrangeOverride(Size finalSize)
        {
            var width = Math.Min(_blockWidth, finalSize.Width);
            _content.Arrange(new Rect((finalSize.Width - width) / 2, 0, width, finalSize.Height));
            return finalSize;
        }

        /// <summary>Traverses layout containers only, stopping at each form row and each collapsed branch.</summary>
        private static IEnumerable<FormLine> VisibleLines(UIElement element)
        {
            if (element.Visibility != Visibility.Visible)
            {
                yield break;
            }
            if (element is Border { Child: FormLine line })
            {
                yield return line;
            }
            else if (element is UserControl { Content: UIElement content })
            {
                foreach (var nested in VisibleLines(content))
                {
                    yield return nested;
                }
            }
            else if (element is Panel panel)
            {
                foreach (var child in panel.Children)
                {
                    foreach (var nested in VisibleLines(child))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }

    /// <summary>Measures the intrinsic cells and projects a shared caption column or a narrow stacked row.</summary>
    private sealed class FormLine : Panel
    {
        private readonly FrameworkElement _caption;
        private readonly FrameworkElement _field;
        private double? _sharedCaptionWidth;
        private bool _stack;
        private double _captionWidth;

        /// <summary>Keeps the supplied label and editor as direct UI children.</summary>
        internal FormLine(FrameworkElement caption, FrameworkElement field)
        {
            _caption = caption;
            _field = field;
            Children.Add(caption);
            Children.Add(field);
            AlignCaption(_caption, stacked: false);
        }

        internal double NaturalCaptionWidth { get; private set; }
        internal double NaturalFieldWidth { get; private set; }
        internal bool StretchField => _field.HorizontalAlignment == HorizontalAlignment.Stretch;

        /// <summary>Invalidates the native measure only when this form's shared layout changes.</summary>
        internal void ShareColumn(double width, bool stacked)
        {
            if (_sharedCaptionWidth == width && _stack == stacked)
            {
                return;
            }
            _sharedCaptionWidth = width;
            _stack = stacked;
            AlignCaption(_caption, stacked);
            InvalidateMeasure();
        }

        /// <summary>Measures natural content independently of the last assigned column, then measures actual wrapping.</summary>
        protected override Size MeasureOverride(Size availableSize)
        {
            const double maximumIntrinsicWidth = 512;
            var intrinsic = new Size(maximumIntrinsicWidth, double.PositiveInfinity);
            _caption.Measure(intrinsic);
            NaturalCaptionWidth = _caption.DesiredSize.Width;
            if (!StretchField)
            {
                _field.Measure(intrinsic);
                NaturalFieldWidth = _field.DesiredSize.Width;
            }
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width
                : NaturalCaptionWidth + ColumnGap + (StretchField ? PreferredFieldWidth : NaturalFieldWidth);
            var stack = _sharedCaptionWidth.HasValue ? _stack : width < MinimumSplitWidth;
            _captionWidth = stack ? width : Math.Min(_sharedCaptionWidth ?? NaturalCaptionWidth, Math.Max(0, width - ColumnGap));
            _caption.Measure(new Size(_captionWidth, double.PositiveInfinity));
            _field.Measure(new Size(stack ? width : Math.Max(0, width - _captionWidth - ColumnGap), double.PositiveInfinity));
            var height = stack ? _caption.DesiredSize.Height + 3 + _field.DesiredSize.Height
                : Math.Max(_caption.DesiredSize.Height, _field.DesiredSize.Height);
            return new Size(width, height);
        }

        /// <summary>Arranges both cells on their common baseline or vertically when space is limited.</summary>
        protected override Size ArrangeOverride(Size finalSize)
        {
            var stack = _sharedCaptionWidth.HasValue ? _stack : finalSize.Width < MinimumSplitWidth;
            if (stack)
            {
                var captionHeight = _caption.DesiredSize.Height;
                _caption.Arrange(new Rect(0, 0, finalSize.Width, captionHeight));
                _field.Arrange(new Rect(0, captionHeight + 3, finalSize.Width, _field.DesiredSize.Height));
            }
            else
            {
                var fieldStart = Math.Min(finalSize.Width, _captionWidth + ColumnGap);
                _caption.Arrange(new Rect(0, 0, _captionWidth, finalSize.Height));
                _field.Arrange(new Rect(fieldStart, 0, finalSize.Width - fieldStart, finalSize.Height));
            }
            return finalSize;
        }
    }

    /// <summary>Aligns plain or grouped captions to the gutter, including secondary text lines.</summary>
    private static void AlignCaption(FrameworkElement caption, bool stacked)
    {
        caption.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var alignment = stacked ? TextAlignment.Left : TextAlignment.Right;
        if (caption is TextBlock text)
        {
            text.TextAlignment = alignment;
        }
        else if (caption is Panel group)
        {
            foreach (var line in group.Children.OfType<TextBlock>())
            {
                line.TextAlignment = alignment;
            }
        }
    }
}
