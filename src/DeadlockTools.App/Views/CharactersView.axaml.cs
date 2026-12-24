using Avalonia.Controls;

namespace DeadlockTools.App.Views;

public sealed partial class CharactersView : UserControl
{
    public CharactersView()
    {
        InitializeComponent();
        _ = new CardGrid(this, RowList, SearchBox, "CardImageHeight");
    }
}
