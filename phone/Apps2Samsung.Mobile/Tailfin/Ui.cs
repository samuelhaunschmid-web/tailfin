using Apps2Samsung.Mobile.Resources.Styles;
using Microsoft.Maui.Controls.Shapes;

namespace Tailfin.Phone;

/// <summary>The building blocks Tailfin's pages are made of.</summary>
public static class Ui
{
    public static Color C(string token) => DesignTheme.ColorOf(token);

    public static Label Title(string text) => new() { Text = text, FontSize = 26, FontFamily = "OpenSansSemibold", TextColor = C("Ink") };

    public static Label Body(string text) => new() { Text = text, FontSize = 15, TextColor = C("Ink"), LineHeight = 1.2 };

    public static Label Muted(string text) => new() { Text = text, FontSize = 13, TextColor = C("Muted"), LineHeight = 1.15 };

    public static Border Card(params View[] rows)
    {
        var stack = new VerticalStackLayout();
        foreach (var row in rows)
        {
            if (stack.Count > 0)
                stack.Add(new BoxView { HeightRequest = 1, Margin = new Thickness(16, 0, 0, 0), Color = C("Hair") });
            stack.Add(row);
        }
        return new Border
        {
            StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 12 },
            BackgroundColor = C("Surface"), Content = stack,
        };
    }

    /// <summary>A coloured note: "Warn", "Ok" or "Bad".</summary>
    public static Border Note(string kind, string text) => new()
    {
        StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 12 }, Padding = new Thickness(14, 12),
        BackgroundColor = C(kind + "Soft"), Content = new Label { Text = text, FontSize = 14, TextColor = C("Ink"), LineHeight = 1.15 },
    };

    /// <summary>A row of a list that opens something.</summary>
    public static View Row(string title, string? hint, Func<Task> tapped)
    {
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        text.Add(new Label { Text = title, FontSize = 16, FontFamily = "OpenSansSemibold", TextColor = C("Ink") });
        if (hint is not null)
            text.Add(Muted(hint));
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 12, Padding = new Thickness(16, 12), MinimumHeightRequest = 52,
        };
        grid.Add(text, 0, 0);
        grid.Add(new Label { Text = "›", FontSize = 22, TextColor = C("Muted"), VerticalOptions = LayoutOptions.Center }, 1, 0);
        SemanticProperties.SetDescription(grid, hint is null ? title : $"{title}. {hint}");
        var busy = false; // a double tap must not open two pages
        var gesture = new TapGestureRecognizer();
        gesture.Tapped += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            try { await tapped(); }
            finally { busy = false; }
        };
        grid.GestureRecognizers.Add(gesture);
        return grid;
    }

    /// <summary>A numbered step, with more under it if it needs more than text.</summary>
    public static View Step(int number, string title, string? hint, params View[] more)
    {
        var text = new VerticalStackLayout { Spacing = 4, Padding = new Thickness(0, 3, 0, 0) };
        text.Add(new Label { Text = title, FontSize = 15, FontFamily = "OpenSansSemibold", TextColor = C("Ink") });
        if (hint is not null)
            text.Add(Muted(hint));
        foreach (var view in more)
            text.Add(view);
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(28), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12, Padding = new Thickness(16, 12),
        };
        grid.Add(new Border
        {
            WidthRequest = 28, HeightRequest = 28, StrokeThickness = 0, VerticalOptions = LayoutOptions.Start,
            StrokeShape = new RoundRectangle { CornerRadius = 14 }, BackgroundColor = C("Accent"),
            Content = new Label
            {
                Text = number.ToString(), FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = C("OnAccent"),
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            },
        }, 0, 0);
        grid.Add(text, 1, 0);
        return grid;
    }

    public static Button Primary(string text, Func<Task> clicked) => Button(text, "PrimaryButton", clicked);

    public static Button Soft(string text, Func<Task> clicked) => Button(text, "SoftButton", clicked);

    public static Button Link(string text, string url)
    {
        var button = Button(text, "RowButton", () => Launcher.Default.OpenAsync(url));
        button.HorizontalOptions = LayoutOptions.Start;
        button.Margin = new Thickness(0, 4, 0, 0);
        return button;
    }

    private static Button Button(string text, string style, Func<Task> clicked)
    {
        var button = new Button { Text = text, Style = (Style)Application.Current!.Resources[style] };
        button.Clicked += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await clicked(); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}

/// <summary>A scrolling page of blocks.</summary>
public abstract class TailfinPage : ContentPage
{
    protected VerticalStackLayout Blocks { get; } = new() { Padding = new Thickness(16, 8, 16, 32), Spacing = 14 };

    protected TailfinPage(string title)
    {
        Title = title;
        BackgroundColor = Ui.C("Bg");
        Content = new ScrollView { Content = Blocks };
    }

    protected void Add(params View[] views)
    {
        foreach (var view in views)
            Blocks.Add(view);
    }
}
