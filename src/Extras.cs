using System.Windows.Controls;

namespace TaskGlass;

/// <summary>Places where your own additions can hook in. Put them in a folder called "private"; without one, nothing happens here.</summary>
static partial class Extras
{
    public static void AddToBar(Bar bar, Panel left, Grid whole) => Bar_(bar, left, whole);
    /// <summary>Switches of your own for the features page. Call App.RefreshBars after a change.</summary>
    public static Panel ForSettings(Look look) { var p = Ui.Column(); Settings_(p, look); return p; }
    /// <summary>Called when the look of a bar may have changed.</summary>
    public static void Refresh() => Refresh_();

    static partial void Bar_(Bar bar, Panel left, Grid whole);
    static partial void Settings_(Panel list, Look look);
    static partial void Refresh_();
}
