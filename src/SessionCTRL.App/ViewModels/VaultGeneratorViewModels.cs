using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Security;

namespace SessionCTRL.App.ViewModels;

public sealed record GeneratorModeOption(string Key, string Label);

/// <summary>Standalone strong password / passphrase generator dialog with entropy meter and 30 s clipboard clearing.</summary>
public sealed partial class PasswordGeneratorDialog : DialogBase<string>
{
    private readonly Hub _hub;

    public PasswordGeneratorDialog(Hub hub)
    {
        _hub = hub;
        Title = "Password generator";
        Width = 560;
        Modes = new[]
        {
            new GeneratorModeOption("password", "Random password (letters, digits, symbols)"),
            new GeneratorModeOption("passphrase", "Passphrase (random words)"),
        };
        _selectedMode = Modes[0];
        Regenerate();
    }

    public IReadOnlyList<GeneratorModeOption> Modes { get; }

    [ObservableProperty] private GeneratorModeOption _selectedMode;
    [ObservableProperty] private string _lengthText = "24";
    [ObservableProperty] private bool _uppercase = true;
    [ObservableProperty] private bool _lowercase = true;
    [ObservableProperty] private bool _digits = true;
    [ObservableProperty] private bool _symbols = true;
    [ObservableProperty] private string _wordCountText = "5";
    [ObservableProperty] private string _separator = "-";
    [ObservableProperty] private bool _passphraseNumber = true;
    [ObservableProperty] private string _generatedPassword = "";
    [ObservableProperty] private string? _strengthText;

    public bool IsPassphrase => SelectedMode?.Key == "passphrase";
    public bool IsPasswordMode => !IsPassphrase;
    public string LengthLabel => string.IsNullOrEmpty(GeneratedPassword) ? "" : $"{GeneratedPassword.Length} characters";

    partial void OnSelectedModeChanged(GeneratorModeOption value) { OnPropertyChanged(nameof(IsPassphrase)); OnPropertyChanged(nameof(IsPasswordMode)); Regenerate(); }
    partial void OnLengthTextChanged(string value) => Regenerate();
    partial void OnUppercaseChanged(bool value) => Regenerate();
    partial void OnLowercaseChanged(bool value) => Regenerate();
    partial void OnDigitsChanged(bool value) => Regenerate();
    partial void OnSymbolsChanged(bool value) => Regenerate();
    partial void OnWordCountTextChanged(string value) => Regenerate();
    partial void OnSeparatorChanged(string value) => Regenerate();
    partial void OnPassphraseNumberChanged(bool value) => Regenerate();

    private void Regenerate()
    {
        if (IsPassphrase)
        {
            var words = int.TryParse(WordCountText, out var w) ? Math.Clamp(w, PasswordGenerator.MinPassphraseWords, PasswordGenerator.MaxPassphraseWords) : 5;
            GeneratedPassword = PasswordGenerator.GeneratePassphrase(words, string.IsNullOrEmpty(Separator) ? "-" : Separator, capitalize: true, includeNumber: PassphraseNumber);
            var bits = PasswordGenerator.PassphraseEntropyBits(words, PassphraseNumber);
            var label = bits >= 100 ? "Very strong" : bits >= 70 ? "Strong" : bits >= 50 ? "Fair" : "Weak";
            StrengthText = $"{label} — {bits:0} bits of entropy, {words} words from a {PasswordGenerator.PassphraseVocabularySize}-word list.";
            return;
        }
        var length = int.TryParse(LengthText, out var l) ? Math.Clamp(l, PasswordGenerator.MinLength, PasswordGenerator.MaxLength) : 24;
        GeneratedPassword = PasswordGenerator.Generate(new PasswordGeneratorOptions
        {
            Length = length, Upper = Uppercase, Lower = Lowercase, Digits = Digits, Symbols = Symbols,
        });
        StrengthText = PasswordGenerator.Describe(GeneratedPassword) + (Symbols ? "" : " (symbols off)");
    }

    [RelayCommand]
    private void Copy()
    {
        if (string.IsNullOrEmpty(GeneratedPassword)) return;
        if (!SecretClipboard.Copy(GeneratedPassword, () => _hub.Notify.Info("Clipboard cleared", "The generated password was removed from the clipboard after 30 seconds.")))
        {
            _hub.Notify.Warning("The clipboard is busy", "Try copying again.");
            return;
        }
        _hub.Notify.Info("Password copied", $"The clipboard will be cleared in {SecretClipboard.ClearSeconds} seconds.");
    }

    [RelayCommand]
    private void Use() => Complete(GeneratedPassword);
}
