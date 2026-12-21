using Avalonia.Controls;
using Avalonia.Input;
using DeadlockTools.App.Services;
using DeadlockTools.App.Theme;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Page.PageTransition = Motion.PageTransition();
        ClipboardService.Attach(this);
        DialogService.Attach(this);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel main)
        {
            return;
        }

        // Ctrl+1 to Ctrl+5 switch pages; Escape leaves a hero for the grid.
        if (e.KeyModifiers == KeyModifiers.Control && e.Key >= Key.D1 && e.Key - Key.D1 < main.NavItems.Count && !main.IsFirstRun)
        {
            main.ShowPage(e.Key - Key.D1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && main.CurrentPage is HeroViewModel)
        {
            main.BackToCharacters();
            e.Handled = true;
        }
    }
}
