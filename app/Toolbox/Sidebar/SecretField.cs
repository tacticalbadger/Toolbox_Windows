using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Toolbox.Model;

namespace Toolbox.Sidebar;

/// <summary>
/// What a password field with an eye holds and shows, apart from any view.
///
/// The field of a secret that is already in the vault starts empty, with
/// dots in place of the secret: always eight, so they say that something is
/// stored and nothing about its length. Typing replaces what is stored and
/// leaving the field alone keeps it, as before. The eye fetches the stored
/// secret (<c>stored</c>, which has Windows confirm it is you each time),
/// and hiding it takes it out of the field again, so that showing it once
/// more asks once more.
/// </summary>
internal sealed class SecretReveal
{
    /// <summary>The dots that stand for a stored secret. Eight, whatever its length.</summary>
    public static readonly string Placeholder = new('•', 8);

    private readonly Func<Task<string?>>? stored;

    /// <summary>The stored secret, while it is on show and has not been edited.</summary>
    private string? fetched;

    /// <param name="stored">
    /// Fetches the stored secret for this field, or null when the vault has
    /// none. The parameter itself is null when nothing is stored that could
    /// be shown: a new record, or one kept somewhere else.
    /// </param>
    public SecretReveal(Func<Task<string?>>? stored = null) => this.stored = stored;

    /// <summary>What the field holds: what was typed, or the stored secret while it is on show.</summary>
    public string Text { get; private set; } = "";

    /// <summary>Whether the characters can be read, and not dots.</summary>
    public bool Shown { get; private set; }

    /// <summary>The stored secret has been asked for and has not arrived (the question is on screen).</summary>
    public bool Fetching { get; private set; }

    /// <summary>Why the stored secret could not be shown, in words for the user.</summary>
    public string? Problem { get; private set; }

    /// <summary>Something here changed: the view draws it again.</summary>
    public event Action? Changed;

    /// <summary>Dots stand for a stored secret while nothing is typed over it.</summary>
    public bool ShowsPlaceholder => stored is not null && Text.Length == 0;

    /// <summary>The eye has something to show: what was typed, or what is stored.</summary>
    public bool CanToggle => !Fetching && (Text.Length > 0 || stored is not null);

    public string Tip => Shown ? "Hide" : Text.Length == 0 && stored is not null ? "Show what is stored" : "Show";

    /// <summary>The user typed in the field.</summary>
    public void Type(string text)
    {
        if (text == Text) return;
        Text = text;
        // Edited: it is what the user typed now, not what was fetched.
        if (text != fetched) fetched = null;
        Changed?.Invoke();
    }

    /// <summary>The eye was pressed.</summary>
    public async Task ToggleAsync()
    {
        if (Fetching) return;
        Problem = null;
        if (Shown)
        {
            // What was fetched goes back to being in the vault only.
            if (fetched is not null && Text == fetched) Text = "";
            fetched = null;
            Shown = false;
            Changed?.Invoke();
            return;
        }
        // What the user typed is theirs to look at.
        if (Text.Length > 0 || stored is null)
        {
            Shown = true;
            Changed?.Invoke();
            return;
        }
        Fetching = true;
        Changed?.Invoke();
        try
        {
            var secret = await stored();
            if (string.IsNullOrEmpty(secret))
            {
                Problem = "Nothing is stored for this field.";
            }
            else if (Text.Length == 0)
            {
                fetched = secret;
                Text = secret;
                Shown = true;
            }
            // Typed into while the question was on screen: what was typed stays.
        }
        catch (VaultException e) when (e.IsCancellation)
        {
            // The question was not answered: the field stays as it is.
        }
        catch (Exception e)
        {
            Problem = Errors.Describe(e);
        }
        finally
        {
            Fetching = false;
            Changed?.Invoke();
        }
    }
}

/// <summary>
/// A password field that can show what it holds. Hidden, it is dots, as a
/// password field is; the eye beside it shows the characters and hides them
/// again. See <see cref="SecretReveal"/> for what it does with a secret that
/// is already in the vault. A new editor field for a secret uses this; a
/// stored secret is handed to a view in no other way.
/// </summary>
internal sealed class SecretField : Grid
{
    // The eye, and the eye struck through, of the system's icon font.
    private static readonly string EyeGlyph = ((char)0xE7B3).ToString();
    private static readonly string HideGlyph = ((char)0xED1A).ToString();

    private readonly SecretReveal reveal;
    private readonly Action<string> changed;
    private readonly string label;
    private readonly PasswordBox dots = new();
    private readonly TextBox plain = new();
    private readonly TextBlock placeholder = new();
    private readonly TextBlock glyph = new();
    private readonly Button eye = new();
    private readonly TextBlock problem = new();
    private bool updating;

    /// <param name="label">What the field is called, for the eye's name ("Show Password").</param>
    /// <param name="automationId">The id of the box of dots; the readable box is that with "Shown", the eye with "Eye".</param>
    /// <param name="changed">Receives what the field holds whenever it changes.</param>
    /// <param name="stored">How to get at the secret in the vault; null when there is none to show.</param>
    public SecretField(string label, string automationId, Action<string> changed, Func<Task<string?>>? stored = null)
    {
        this.label = label;
        this.changed = changed;
        reveal = new SecretReveal(stored);

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AutomationProperties.SetAutomationId(dots, automationId);
        AutomationProperties.SetName(dots, label);
        dots.PasswordChanged += (_, _) =>
        {
            if (!updating) reveal.Type(dots.Password);
        };
        Children.Add(dots);

        plain.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(plain, automationId + "Shown");
        AutomationProperties.SetName(plain, label);
        plain.TextChanged += (_, _) =>
        {
            if (!updating) reveal.Type(plain.Text);
        };
        Children.Add(plain);

        // Dots for a stored secret, over the empty box, in the colour of a hint.
        placeholder.Text = SecretReveal.Placeholder;
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(11, 0, 8, 0);
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        Children.Add(placeholder);

        glyph.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        glyph.FontSize = 14;
        eye.Content = glyph;
        eye.Margin = new Thickness(6, 0, 0, 0);
        eye.Padding = new Thickness(8, 5, 8, 5);
        eye.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(eye, automationId + "Eye");
        eye.Click += async (_, _) => await reveal.ToggleAsync();
        SetColumn(eye, 1);
        Children.Add(eye);

        problem.FontSize = 12;
        problem.TextWrapping = TextWrapping.Wrap;
        problem.Margin = new Thickness(0, 3, 0, 0);
        problem.Visibility = Visibility.Collapsed;
        problem.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        AutomationProperties.SetAutomationId(problem, automationId + "Problem");
        SetRow(problem, 1);
        SetColumnSpan(problem, 2);
        Children.Add(problem);

        reveal.Changed += Refresh;
        Refresh();
    }

    /// <summary>What the field holds and shows.</summary>
    internal SecretReveal Reveal => reveal;

    /// <summary>Brings the two boxes, the dots and the eye in line with what the field holds.</summary>
    private void Refresh()
    {
        updating = true;
        try
        {
            // The box that is out of sight holds nothing: a secret on show is
            // in one place, and one that was hidden again is in none.
            if (reveal.Shown)
            {
                if (plain.Text != reveal.Text) plain.Text = reveal.Text;
                if (dots.Password.Length > 0) dots.Clear();
            }
            else
            {
                if (dots.Password != reveal.Text) dots.Password = reveal.Text;
                if (plain.Text.Length > 0) plain.Clear();
            }
        }
        finally
        {
            updating = false;
        }
        var hadKeyboard = dots.IsKeyboardFocusWithin || plain.IsKeyboardFocusWithin;
        plain.Visibility = reveal.Shown ? Visibility.Visible : Visibility.Collapsed;
        dots.Visibility = reveal.Shown ? Visibility.Collapsed : Visibility.Visible;
        // The keyboard stays in the field when one box takes the other's place.
        if (hadKeyboard)
        {
            if (reveal.Shown)
            {
                plain.Focus();
                plain.CaretIndex = plain.Text.Length;
            }
            else
            {
                dots.Focus();
            }
        }
        placeholder.Visibility = !reveal.Shown && reveal.ShowsPlaceholder ? Visibility.Visible : Visibility.Collapsed;

        glyph.Text = reveal.Shown ? HideGlyph : EyeGlyph;
        eye.IsEnabled = reveal.CanToggle;
        eye.ToolTip = reveal.Tip;
        AutomationProperties.SetName(eye, (reveal.Shown ? "Hide " : "Show ") + label);

        problem.Text = reveal.Problem ?? "";
        problem.Visibility = reveal.Problem is null ? Visibility.Collapsed : Visibility.Visible;

        changed(reveal.Text);
    }
}
