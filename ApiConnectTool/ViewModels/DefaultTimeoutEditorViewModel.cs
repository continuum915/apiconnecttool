using CommunityToolkit.Mvvm.ComponentModel;
using ApiConnectTool.Models;
using ApiConnectTool.Services.Localization;

namespace ApiConnectTool.ViewModels;

/// <summary>Collection Settings' default timeout: either the Preferences default or the
/// collection's own. Edits apply to the collection straight away; the settings window saves on
/// close.</summary>
public sealed partial class DefaultTimeoutEditorViewModel : ObservableObject
{
    private readonly RequestCollection _collection;

    [ObservableProperty] private bool _usePreferencesDefault;
    [ObservableProperty] private int _seconds;

    public DefaultTimeoutEditorViewModel(RequestCollection collection, int preferencesSeconds)
    {
        _collection = collection;
        UsePreferencesDefaultLabel = string.Format(AppLocalization.Get("Str.Collection.UsePreferencesTimeout"), preferencesSeconds);
        _usePreferencesDefault = collection.DefaultTimeoutSeconds is not > 0;
        _seconds = collection.DefaultTimeoutSeconds is > 0 and var own ? own : preferencesSeconds;
    }

    /// <summary>"Use the Preferences default (N seconds)".</summary>
    public string UsePreferencesDefaultLabel { get; }

    partial void OnUsePreferencesDefaultChanged(bool value) => Apply();
    partial void OnSecondsChanged(int value) => Apply();

    private void Apply() => _collection.DefaultTimeoutSeconds = UsePreferencesDefault || Seconds <= 0 ? null : Seconds;
}
