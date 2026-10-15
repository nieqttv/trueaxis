using System.Windows;
using System.Windows.Controls;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>A dialog shown over the window on a scrim, Taelo's sheet pattern.</summary>
public class Sheet : UserControl
{
    protected static Backend B => MainWindow.Instance.Backend;

    /// <summary>A modal sheet only closes through its own buttons.</summary>
    public bool Modal { get; protected set; }

    public Sheet()
    {
        Focusable = false;
        DataContext = MainWindow.Instance?.Backend;
    }

    public virtual void OnOpened() { }
    public virtual void OnClosed() { }

    /// <summary>Called every frame while the sheet is open.</summary>
    public virtual void Frame() { }

    protected void Close() => MainWindow.Instance.CloseSheet(this);

    protected static void Show(Sheet next) => MainWindow.Instance.ShowSheet(next);

    protected void Close_Click(object sender, RoutedEventArgs e) => Close();
}
