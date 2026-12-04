using System.Collections.ObjectModel;
using ApiConnectTool.Models;
using ApiConnectTool.ViewModels;
using Xunit;

namespace ApiConnectTool.Tests.ViewModels;

/// <summary>Editing default timeouts: a request tab shows and sends the default until given its
/// own; Collection Settings and Preferences change the default it shows.</summary>
public class DefaultTimeoutEditingTests
{
    private readonly RequestCollection _api = new() { Name = "API" };
    private readonly RequestItem _request = new() { Name = "list", Url = "https://api.example.test/list" };
    private readonly FakeWorkspaceService _service;
    private readonly MainWindowViewModel _vm;

    public DefaultTimeoutEditingTests()
    {
        _api.Requests.Add(_request);
        _service = new FakeWorkspaceService
        {
            WorkspaceToReturn = new Workspace { DefaultTimeoutSeconds = 45, Collections = new ObservableCollection<RequestCollection> { _api } }
        };
        _vm = new MainWindowViewModel(_service);
    }

    private RequestTabViewModel OpenTab()
    {
        _vm.OpenRequestCommand.Execute(_request);
        return _vm.ActiveTab!;
    }

    [Fact]
    public void ARequestWithoutItsOwnTimeout_ShowsThePreferencesDefault()
    {
        var tab = OpenTab();

        Assert.True(tab.UseDefaultTimeout);
        Assert.Equal(45, tab.TimeoutSeconds);
        Assert.Equal("The default comes from Preferences.", tab.DefaultTimeoutSource);
        Assert.False(tab.IsDirty);
        Assert.Null(tab.CreateSnapshot().TimeoutSeconds);
    }

    [Fact]
    public void TypingATimeout_MakesItTheRequestsOwn_AndUseDefaultRevertsIt()
    {
        var tab = OpenTab();

        tab.TimeoutSeconds = 10;

        Assert.False(tab.UseDefaultTimeout);
        Assert.True(tab.IsDirty);
        Assert.Equal(10, tab.CreateSnapshot().TimeoutSeconds);

        tab.UseDefaultTimeout = true;

        Assert.Equal(45, tab.TimeoutSeconds);
        Assert.Null(tab.CreateSnapshot().TimeoutSeconds);
    }

    [Fact]
    public void ARequestWithItsOwnTimeout_OpensWithIt()
    {
        _request.TimeoutSeconds = 7;

        var tab = OpenTab();

        Assert.False(tab.UseDefaultTimeout);
        Assert.Equal(7, tab.TimeoutSeconds);
        Assert.False(tab.IsDirty);
    }

    [Fact]
    public void CollectionSettingsDefault_ReachesOpenTabsWhenSaved_WithoutMakingThemDirty()
    {
        var tab = OpenTab();
        var settings = _vm.CreateCollectionSettings(_api);
        Assert.True(settings.DefaultTimeout.UsePreferencesDefault);
        Assert.Equal("Use the Preferences default (45 seconds)", settings.DefaultTimeout.UsePreferencesDefaultLabel);

        settings.DefaultTimeout.UsePreferencesDefault = false;
        settings.DefaultTimeout.Seconds = 120;
        settings.FlushChanges();

        Assert.Equal(120, _api.DefaultTimeoutSeconds);
        Assert.Equal(120, tab.TimeoutSeconds);
        Assert.Equal("The default comes from this request's collection settings.", tab.DefaultTimeoutSource);
        Assert.False(tab.IsDirty);

        settings = _vm.CreateCollectionSettings(_api);
        settings.DefaultTimeout.UsePreferencesDefault = true;
        settings.FlushChanges();

        Assert.Null(_api.DefaultTimeoutSeconds);
        Assert.Equal(45, tab.TimeoutSeconds);
    }

    [Fact]
    public void PreferencesDefault_IsSavedAndReachesOpenTabs()
    {
        var tab = OpenTab();
        var savesBefore = _service.SaveCallCount;

        _vm.DefaultTimeoutSeconds = 90;

        Assert.Equal(90, _service.WorkspaceToReturn!.DefaultTimeoutSeconds);
        Assert.Equal(savesBefore + 1, _service.SaveCallCount);
        Assert.Equal(90, tab.TimeoutSeconds);
        Assert.False(tab.IsDirty);
    }
}
