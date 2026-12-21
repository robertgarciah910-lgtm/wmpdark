using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace WmpDark
{
    /// <summary>
    /// Width bookkeeping for the library table. A column whose field no row in the current
    /// view can fill is collapsed, so the table only shows the facts the files it lists
    /// actually carry; the header and the row templates read the same widths. Any visible
    /// column can be resized by dragging the right edge of its header.
    /// </summary>
    public sealed class LibraryColumns : INotifyPropertyChanged
    {
        // The 32 px cover thumbnail column is always on show at this width; the title column
        // is always on show and resizable like every other one.
        private const double ArtWidth = 40;

        private static readonly Dictionary<string, double> DefaultWidths =
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["Title"] = 200,
                ["Number"] = 28,
                ["Length"] = 64,
                ["Rating"] = 66,
                ["Artist"] = 150,
                ["Album"] = 120,
                ["Composer"] = 110,
                ["Size"] = 76,
                ["Parental"] = 92,
                ["Type"] = 48,
                ["BitRate"] = 78,
                // The three technical columns: narrow, right-aligned numbers, and hidden the
                // moment no file in the view carries them, like every other optional field.
                ["SampleRate"] = 74,
                ["Bits"] = 56,
                ["Channels"] = 62
            };

        // Floors for a drag: a column cannot be collapsed to zero, so its header edge stays
        // reachable and the user can always drag it back out.
        private static readonly Dictionary<string, double> MinWidths =
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["Title"] = 80,
                ["Number"] = 24,
                ["Length"] = 40,
                ["Rating"] = 44,
                ["Artist"] = 70,
                ["Album"] = 60,
                ["Composer"] = 60,
                ["Size"] = 50,
                ["Parental"] = 50,
                ["Type"] = 36,
                ["BitRate"] = 54,
                ["SampleRate"] = 50,
                ["Bits"] = 40,
                ["Channels"] = 44
            };

        private const double TitleMaxWidth = 800;

        // Declared after the widths: the static constructor would otherwise build Current
        // with an empty defaults table.
        public static LibraryColumns Current { get; } = new LibraryColumns();

        // Title stays on show in every view; only the optional columns can be hidden.
        private static readonly HashSet<string> OptionalColumns =
            new HashSet<string>(DefaultWidths.Keys.Where(key => !string.Equals(key, "Title", StringComparison.Ordinal)),
                StringComparer.Ordinal);

        private readonly Dictionary<string, double> _widths =
            new Dictionary<string, double>(DefaultWidths, StringComparer.Ordinal);

        private readonly HashSet<string> _hidden = new HashSet<string>(StringComparer.Ordinal);

        public LibraryColumns()
        {
            TotalWidth = FullWidth();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Table width: the columns still on show plus the fixed thumbnail column.</summary>
        public double TotalWidth { get; private set; }

        public bool IsVisible(string column) => !_hidden.Contains(column);

        /// <summary>Current width in pixels, or zero when the column is hidden or unknown.</summary>
        public double WidthValue(string column) =>
            _hidden.Contains(column) || !_widths.TryGetValue(column, out double width) ? 0 : width;

        public GridLength WidthOf(string column)
        {
            double width = WidthValue(column);
            return width > 0 ? new GridLength(width) : new GridLength(0);
        }

        public Visibility VisibilityOf(string column) =>
            _hidden.Contains(column) ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>
        /// Resizes a visible column, clamped between its floor and its ceiling, and tells
        /// every binding on the table to read the new widths.
        /// </summary>
        public void SetWidth(string column, double width)
        {
            if (double.IsNaN(width) || double.IsInfinity(width)
                || _hidden.Contains(column)
                || !_widths.TryGetValue(column, out double current))
            {
                return;
            }

            double floor = MinWidths.TryGetValue(column, out double minimum) ? minimum : 24;
            double defaultWidth = DefaultWidths[column];
            double ceiling = string.Equals(column, "Title", StringComparison.Ordinal)
                ? TitleMaxWidth
                : Math.Max(defaultWidth * 4, 320);
            double next = Math.Max(floor, Math.Min(ceiling, width));

            if (Math.Abs(next - current) < 0.01)
            {
                return;
            }

            _widths[column] = next;
            TotalWidth = FullWidth();

            // An empty name tells every binding on this object to read again.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        /// <summary>Restores one column to its default width.</summary>
        public void ResetWidth(string column)
        {
            if (DefaultWidths.TryGetValue(column, out double width))
            {
                SetWidth(column, width);
            }
        }

        /// <summary>Hides exactly these columns; every other one is shown at its width.</summary>
        public void Hide(IEnumerable<string> columns)
        {
            var next = new HashSet<string>(columns, StringComparer.Ordinal);
            next.IntersectWith(OptionalColumns);

            if (next.SetEquals(_hidden))
            {
                return;
            }

            _hidden.Clear();
            _hidden.UnionWith(next);
            TotalWidth = FullWidth();

            // An empty name tells every binding on this object to read again.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private double FullWidth() =>
            ArtWidth + _widths.Where(pair => !_hidden.Contains(pair.Key)).Sum(pair => pair.Value);
    }

    /// <summary>Column width, or zero when the column was hidden for the current view.</summary>
    public sealed class LibraryColumnWidthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            LibraryColumns.Current.WidthOf(parameter as string ?? string.Empty);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>Header visibility for a library column.</summary>
    public sealed class LibraryColumnVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            LibraryColumns.Current.VisibilityOf(parameter as string ?? string.Empty);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
