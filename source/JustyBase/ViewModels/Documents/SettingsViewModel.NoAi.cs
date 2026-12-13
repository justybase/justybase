using CommunityToolkit.Mvvm.Input;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// No-AI build stubs for the embedded FIM settings surface. The XAML stays unchanged so the
/// settings window keeps compiling; the AI navigation entries are removed from
/// <see cref="SettingsSections"/> by the main file, so these pages are unreachable.
/// </summary>
public partial class SettingsViewModel
{
    // ── Embedded FIM ───────────────────────────────────────────────────────
    public int EmbeddedFimDebounceMs { get; set; } = 600;
    public IReadOnlyList<FimDebounceChoiceItem> EmbeddedFimDebounceChoices { get; } = [new(600, "600 ms")];
    public FimDebounceChoiceItem? SelectedEmbeddedFimDebounce { get; set; } = new(600, "600 ms");
    public bool EnableEmbeddedFimAi { get; set; }
    public int EmbeddedFimMaxTokens { get; set; } = 256;
    public string EmbeddedFimMaxTokensLabel => string.Empty;
    public int EmbeddedFimMaxPromptTokens { get; set; } = 4096;
    public double EmbeddedFimPrefixPercentage { get; set; } = 0.65;
    public double EmbeddedFimSuffixPercentage { get; set; } = 0.35;
    public bool EmbeddedFimSchemaContext { get; set; } = true;
    public int EmbeddedFimSchemaContextMaxTokens { get; set; } = 256;
    public string EmbeddedFimSchemaContextMaxTokensLabel => string.Empty;
    public int EmbeddedFimCtxSize { get; set; } = 4096;
    public IReadOnlyList<FimPresetChoiceItem> EmbeddedFimPresetChoices { get; } = [new("balanced", "Balanced", string.Empty)];
    public FimPresetChoiceItem? SelectedEmbeddedFimPreset { get; set; } = new("balanced", "Balanced", string.Empty);
    public string SelectedEmbeddedFimPresetNotes => string.Empty;
    public bool EmbeddedFimPreferVulkan { get; set; }
    public int EmbeddedFimGpuLayers { get; set; } = 99;
    public bool EmbeddedFimGpuLayersEnabled => false;
    public string EmbeddedFimGpuLayersLabel => string.Empty;
    public IReadOnlyList<FimModelChoiceItem> FimModelChoices { get; } = [];
    public FimModelChoiceItem? SelectedEmbeddedFimModel { get; set; }
    public string SelectedEmbeddedFimModelNotes => string.Empty;
    public string FimModelsDirectory => string.Empty;
    public string FimModelDiskStatus => string.Empty;
    public bool FimModelPresentOnDisk => false;
    public string FimPrepareStatusMessage => string.Empty;
    public double FimPrepareProgressValue => 0;
    public string FimPrepareProgressPercentText => string.Empty;
    public bool FimPrepareIsIndeterminate => false;
    public bool FimPrepareInProgress => false;
    public bool CanDeleteEmbeddedFimModel => false;
    public bool CanRunEmbeddedFimBenchmark => false;
    public string FimBenchmarkResult { get; set; } = string.Empty;
    public bool CanCopyFimBenchmarkResult => false;

    public IRelayCommand ShowEmbeddedFimModelInFolderCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand OpenSelectedFimModelPageCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand PrepareEmbeddedFimModelCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand CancelEmbeddedFimPrepareCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand DeleteEmbeddedFimModelCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand RunEmbeddedFimBenchmarkCommand { get; } = new RelayCommand(static () => { });
    public IRelayCommand CopyFimBenchmarkResultCommand { get; } = new RelayCommand(static () => { });

}
