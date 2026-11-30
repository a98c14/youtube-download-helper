using System.Windows;
using System.Windows.Controls;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// A table's columns as the user left them (widths, order, the column chooser), to and from <c>app.json</c>
/// (<see cref="ColumnPreference"/>). A column is known by its <see cref="DataGridColumn.SortMemberPath"/>.
/// </summary>
public static class ColumnLayout
{
    /// <summary>The columns as they are now.</summary>
    public static IReadOnlyList<ColumnPreference> Capture(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        return [.. grid.Columns
            .Where(c => !string.IsNullOrEmpty(c.SortMemberPath))
            .Select(c => new ColumnPreference(
                c.SortMemberPath,
                c.Width.IsStar ? c.Width.Value : (c.ActualWidth > 0 ? c.ActualWidth : c.Width.DisplayValue),
                c.Visibility == Visibility.Visible,
                c.DisplayIndex,
                c.Width.IsStar))];
    }

    /// <summary>
    /// Applies saved columns. Unknown keys are ignored, columns the file does not have keep their defaults, widths are
    /// kept within each column's limits, and at least one column stays visible.
    /// </summary>
    public static void Apply(DataGrid grid, IReadOnlyList<ColumnPreference>? columns)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (columns is null || columns.Count == 0)
        {
            return;
        }

        var byKey = grid.Columns.Where(c => !string.IsNullOrEmpty(c.SortMemberPath)).ToDictionary(c => c.SortMemberPath, StringComparer.Ordinal);
        var known = columns.Where(p => byKey.ContainsKey(p.Key)).GroupBy(p => p.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
        foreach (var preference in known)
        {
            var column = byKey[preference.Key];
            if (preference.Star && preference.Width > 0 && double.IsFinite(preference.Width))
            {
                column.Width = new DataGridLength(preference.Width, DataGridLengthUnitType.Star);
            }
            else if (!preference.Star && preference.Width > 0 && double.IsFinite(preference.Width))
            {
                column.Width = new DataGridLength(Math.Clamp(preference.Width, column.MinWidth, Math.Max(column.MinWidth, column.MaxWidth)));
            }

            column.Visibility = preference.Visible ? Visibility.Visible : Visibility.Collapsed;
        }

        if (grid.Columns.All(c => c.Visibility != Visibility.Visible))
        {
            grid.Columns[0].Visibility = Visibility.Visible;
        }

        // Display indexes must stay a permutation: place the saved ones in their order, then the rest.
        var order = known.OrderBy(p => p.DisplayIndex).Select(p => byKey[p.Key])
            .Concat(grid.Columns.Where(c => known.All(p => !ReferenceEquals(byKey[p.Key], c))))
            .ToList();
        for (var i = 0; i < order.Count; i++)
        {
            order[i].DisplayIndex = i;
        }
    }
}
