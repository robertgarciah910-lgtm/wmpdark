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
    /// actually carry; the header and the row templates read the same widths.
    /// </summary>
    public sealed class LibraryColumns : INotifyPropertyChanged
    {
        // The title and the 32 px cover thumbnail are always on show.
        private const double TitleWidth = 200;
        private const double ArtWidth = 40;

        private static readonly Dictionary<string, double> DefaultWidths =
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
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

        // Declared after the widths: the static constructor would otherwise build Current
        // with an empty defaults table.
        public static LibraryColumns Current { get; } = new LibraryColumns();

        private readonly HashSet<string> _hidden = new HashSet<string>(StringComparer.Ordinal);

        public LibraryColumns()
        {
            TotalWidth = FullWidth();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Table width: the columns still on show plus title and thumbnail.</summary>
        public double TotalWidth { get; private set; }

        public bool IsVisible(string column) => !_hidden.Contains(column);

        public GridLength WidthOf(string column) =>
            _hidden.Contains(column) ? new GridLength(0) : new GridLength(DefaultWidths[column]);

        public Visibility VisibilityOf(string column) =>
            _hidden.Contains(column) ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Hides exactly these columns; every other one is shown at its usual width.</summary>
        public void Hide(IEnumerable<string> columns)
        {
            var next = new HashSet<string>(columns, StringComparer.Ordinal);
            next.IntersectWith(DefaultWidths.Keys);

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
            ArtWidth + TitleWidth
            + DefaultWidths.Where(pair => !_hidden.Contains(pair.Key)).Sum(pair => pair.Value);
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
