using Toolbox.Model;
using Toolbox.Sidebar;

namespace Toolbox.Tests;

/// <summary>
/// What a password field with an eye holds and shows (SecretReveal), and
/// when showing a stored secret asks Windows to confirm it is the owner.
/// </summary>
public class SecretFieldTests
{
    /// <summary>A vault that answers with one secret and counts how often it was asked.</summary>
    private sealed class Stored(string? secret)
    {
        public int Asked { get; private set; }

        public Exception? Fails { get; set; }

        public Task<string?> Fetch()
        {
            Asked++;
            return Fails is null ? Task.FromResult(secret) : Task.FromException<string?>(Fails);
        }
    }

    [Fact]
    public async Task WhatWasTypedIsShownAndHiddenAndStaysWhatWasTyped()
    {
        var field = new SecretReveal();
        Assert.False(field.CanToggle); // nothing typed, nothing stored: nothing for the eye to show
        Assert.False(field.ShowsPlaceholder);

        field.Type("hunter2");
        Assert.True(field.CanToggle);
        Assert.False(field.Shown);
        Assert.Equal("Show", field.Tip);

        await field.ToggleAsync();
        Assert.True(field.Shown);
        Assert.Equal("hunter2", field.Text);
        Assert.Equal("Hide", field.Tip);

        await field.ToggleAsync();
        Assert.False(field.Shown);
        Assert.Equal("hunter2", field.Text); // typed text is not taken away by hiding it
    }

    [Fact]
    public async Task AStoredSecretIsDotsUntilTheEyeFetchesItAndIsPutAwayAgain()
    {
        var vault = new Stored("s3cret-in-the-vault");
        var field = new SecretReveal(vault.Fetch);

        Assert.Equal("", field.Text); // the field holds nothing until it is asked for
        Assert.True(field.ShowsPlaceholder);
        Assert.Equal(8, SecretReveal.Placeholder.Length); // eight dots, whatever the length of what is stored
        Assert.True(field.CanToggle);
        Assert.Equal("Show what is stored", field.Tip);
        Assert.Equal(0, vault.Asked);

        await field.ToggleAsync();
        Assert.True(field.Shown);
        Assert.Equal("s3cret-in-the-vault", field.Text);
        Assert.False(field.ShowsPlaceholder);
        Assert.Equal(1, vault.Asked);

        // Hidden again, it is in the vault only: blank keeps what is stored.
        await field.ToggleAsync();
        Assert.False(field.Shown);
        Assert.Equal("", field.Text);
        Assert.True(field.ShowsPlaceholder);

        // Showing it once more asks once more.
        await field.ToggleAsync();
        Assert.Equal("s3cret-in-the-vault", field.Text);
        Assert.Equal(2, vault.Asked);
    }

    [Fact]
    public async Task AStoredSecretThatWasEditedIsTheUsersToKeep()
    {
        var vault = new Stored("old-password");
        var field = new SecretReveal(vault.Fetch);
        await field.ToggleAsync();

        field.Type("old-password-2");
        await field.ToggleAsync();

        Assert.False(field.Shown);
        Assert.Equal("old-password-2", field.Text); // not emptied: it is what will be saved

        // And shown again without asking the vault: it is what was typed.
        await field.ToggleAsync();
        Assert.Equal("old-password-2", field.Text);
        Assert.Equal(1, vault.Asked);
    }

    [Fact]
    public async Task TypingOverAStoredSecretNeverAsksTheVault()
    {
        var vault = new Stored("stored");
        var field = new SecretReveal(vault.Fetch);

        field.Type("new");
        Assert.False(field.ShowsPlaceholder);
        Assert.Equal("Show", field.Tip);
        await field.ToggleAsync();

        Assert.Equal("new", field.Text);
        Assert.True(field.Shown);
        Assert.Equal(0, vault.Asked);
    }

    [Fact]
    public async Task AQuestionThatIsNotAnsweredLeavesTheFieldAsItWas()
    {
        var vault = new Stored("stored") { Fails = VaultException.Cancelled() };
        var field = new SecretReveal(vault.Fetch);

        await field.ToggleAsync();

        Assert.False(field.Shown);
        Assert.Equal("", field.Text);
        Assert.Null(field.Problem); // backing out is not a fault
        Assert.True(field.ShowsPlaceholder);
        Assert.True(field.CanToggle);
        Assert.False(field.Fetching);
    }

    [Fact]
    public async Task AVaultThatCannotBeOpenedSaysWhyAndShowsNothing()
    {
        var vault = new Stored("stored") { Fails = VaultException.Unavailable("Windows Hello is busy; try again in a moment.") };
        var field = new SecretReveal(vault.Fetch);

        await field.ToggleAsync();

        Assert.False(field.Shown);
        Assert.Equal("", field.Text);
        Assert.Contains("Windows Hello is busy", field.Problem);

        // The next try starts clean.
        vault.Fails = null;
        await field.ToggleAsync();
        Assert.Null(field.Problem);
        Assert.Equal("stored", field.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task NothingStoredUnderTheFieldIsSaidAndNothingIsShown(string? secret)
    {
        var field = new SecretReveal(new Stored(secret).Fetch);

        await field.ToggleAsync();

        Assert.False(field.Shown);
        Assert.Equal("", field.Text);
        Assert.Equal("Nothing is stored for this field.", field.Problem);
    }

    [Fact]
    public async Task WhileTheQuestionIsOnScreenTheEyeWaitsAndTypingWins()
    {
        var answer = new TaskCompletionSource<string?>();
        var asked = 0;
        var field = new SecretReveal(() =>
        {
            asked++;
            return answer.Task;
        });

        var first = field.ToggleAsync();
        Assert.True(field.Fetching);
        Assert.False(field.CanToggle);
        await field.ToggleAsync(); // a second press while the first is waiting does nothing
        Assert.Equal(1, asked);

        // Typed into meanwhile: what was typed stays, and the answer is not put over it.
        field.Type("typed meanwhile");
        answer.SetResult("stored");
        await first;

        Assert.False(field.Fetching);
        Assert.Equal("typed meanwhile", field.Text);
        Assert.False(field.Shown);
    }

    [Fact]
    public async Task TheViewHearsOfEveryChange()
    {
        var field = new SecretReveal(new Stored("stored").Fetch);
        var heard = 0;
        field.Changed += () => heard++;

        field.Type("a");
        field.Type("a"); // the same text again is no change
        Assert.Equal(1, heard);
        field.Type("");
        await field.ToggleAsync(); // fetching begins, and ends
        Assert.Equal(4, heard);
    }

    [Theory]
    [InlineData(true, true, true)]    // open vault, check required: asked before every showing
    [InlineData(false, true, false)]  // opening the vault just now asked already: not twice
    [InlineData(true, false, false)]  // "Confirm It's You" switched off: nothing is asked anywhere
    [InlineData(false, false, false)]
    public void ShowingAStoredSecretAsksForTheOwnerEveryTimeUnlessOpeningTheVaultJustDid(bool vaultWasOpen, bool required, bool asks)
    {
        Assert.Equal(asks, VaultManager.AsksBeforeShowing(vaultWasOpen, required));
    }

    [Fact]
    public void AnEditorSaysWhatTheEyeDoesOnlyWhereSomethingIsStored()
    {
        var inVault = new CredentialDraft(new Credential("c1", "Domain admin", @"CORP\jdoe", new CredentialKind.Vault(), null, false, [], null));
        Assert.True(inVault.IsInVault);
        Assert.Contains("The eye shows", inVault.VaultNote);
        Assert.Contains("private key is not shown", inVault.VaultNote);

        // Kept in 1Password: Toolbox has nothing of it to show.
        var elsewhere = new CredentialDraft(new Credential("c2", "db admin", "svc", new CredentialKind.OnePassword("i1", null, null), null, false, [], null));
        Assert.False(elsewhere.IsInVault);
        Assert.DoesNotContain("eye", elsewhere.VaultNote);
        Assert.False(new CredentialDraft().IsInVault);
        Assert.DoesNotContain("eye", new CredentialDraft().VaultNote);

        var stored = new ConnectionDraft(new Connection("n1", "web01", ConnectionKind.Rdp, "web01.corp.example", 3389, @"CORP\jdoe",
                                                        new AuthKind.StoredPassword(), null, [], null));
        Assert.True(stored.HasStoredPassword);
        Assert.Contains("The eye shows it", stored.StoredPasswordNote);

        var prompted = new ConnectionDraft(new Connection("n2", "web02", ConnectionKind.Rdp, "web02.corp.example", 3389, @"CORP\jdoe",
                                                          new AuthKind.Password(), null, [], null));
        Assert.False(prompted.HasStoredPassword);
        Assert.DoesNotContain("eye", prompted.StoredPasswordNote);

        Assert.Contains("The eye shows it", new RoleCredentialDraft(ProviderRole.Bind, RoleMode.Specify) { HasStored = true }.PasswordNote);
        Assert.DoesNotContain("eye", new RoleCredentialDraft(ProviderRole.Bind, RoleMode.Specify).PasswordNote);
    }
}
