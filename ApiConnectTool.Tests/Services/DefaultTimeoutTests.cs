using System.Text.Json.Nodes;
using ApiConnectTool.Models;
using ApiConnectTool.Services;
using Xunit;

namespace ApiConnectTool.Tests.Services;

/// <summary>Default timeouts: a request's own timeout wins, else its collection's default, else
/// the Preferences default; and data saved before defaults existed adopts them.</summary>
public class DefaultTimeoutTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ApiConnectToolTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void DefaultFor_PrefersTheCollectionThenPreferencesThenThirtySeconds()
    {
        var workspace = new Workspace { DefaultTimeoutSeconds = 45 };

        Assert.Equal(90, RequestTimeouts.DefaultFor(new RequestCollection { DefaultTimeoutSeconds = 90 }, workspace));
        Assert.Equal(45, RequestTimeouts.DefaultFor(new RequestCollection(), workspace));
        Assert.Equal(45, RequestTimeouts.DefaultFor(null, workspace));
        Assert.Equal(30, RequestTimeouts.DefaultFor(null, null));
        Assert.Equal(45, RequestTimeouts.DefaultFor(new RequestCollection { DefaultTimeoutSeconds = 0 }, workspace));
    }

    [Fact]
    public void Resolve_UsesTheRequestsOwnTimeoutWhenSet()
    {
        var collection = new RequestCollection { DefaultTimeoutSeconds = 90 };

        Assert.Equal(TimeSpan.FromSeconds(5), RequestTimeouts.Resolve(new RequestItem { TimeoutSeconds = 5 }, collection, null));
        Assert.Equal(TimeSpan.FromSeconds(90), RequestTimeouts.Resolve(new RequestItem(), collection, null));
    }

    [Fact]
    public void LoadingAnOlderWorkspace_SwitchesRequestsAtThirtySecondsToTheDefault_AndKeepsOthers()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "workspace.json"),
            """{"SchemaVersion":11,"Collections":[{"Name":"api","Requests":[{"Name":"a","TimeoutSeconds":30},{"Name":"b","TimeoutSeconds":90}]}]}""");

        var workspace = new WorkspaceService(_directory).LoadWorkspace();

        var requests = workspace.Collections[0].Requests;
        Assert.Null(requests[0].TimeoutSeconds);
        Assert.Equal(90, requests[1].TimeoutSeconds);
        Assert.Equal(30, workspace.DefaultTimeoutSeconds);
        Assert.Null(workspace.Collections[0].DefaultTimeoutSeconds);
    }

    [Fact]
    public void CurrentWorkspace_KeepsAnExplicitThirtySecondTimeout_AndRoundTripsTheDefaults()
    {
        var service = new WorkspaceService(_directory);
        var collection = new RequestCollection { Name = "api", DefaultTimeoutSeconds = 120 };
        collection.Requests.Add(new RequestItem { Name = "a", TimeoutSeconds = 30 });
        service.SaveWorkspace(new Workspace { DefaultTimeoutSeconds = 15, Collections = { collection } });

        var reopened = service.LoadWorkspace();

        Assert.Equal(15, reopened.DefaultTimeoutSeconds);
        Assert.Equal(120, reopened.Collections[0].DefaultTimeoutSeconds);
        Assert.Equal(30, reopened.Collections[0].Requests[0].TimeoutSeconds);
    }

    [Fact]
    public void Export_CarriesTheCollectionDefault_AndImportOfAnOlderExportAdoptsDefaults()
    {
        var exporter = new CollectionExportService();
        var collection = new RequestCollection { Name = "api", DefaultTimeoutSeconds = 120 };
        collection.Requests.Add(new RequestItem { Name = "a", TimeoutSeconds = 30 });
        var json = exporter.Export(collection, Guid.Empty, includeSecrets: false);

        var current = exporter.Import(json);
        Assert.Equal(120, current.DefaultTimeoutSeconds);
        Assert.Equal(30, current.Requests[0].TimeoutSeconds);

        var older = JsonNode.Parse(json)!;
        older["ExportSchemaVersion"] = 4;
        var upgraded = exporter.Import(older.ToJsonString());
        Assert.Null(upgraded.Requests[0].TimeoutSeconds);
    }

    [Fact]
    public async Task CollectionRun_UsesTheCollectionDefaultForRequestsWithoutTheirOwn()
    {
        var runner = new CollectionRunner(RequestRunnerTests.Runner(_ => new TaskCompletionSource<HttpResponseMessage>().Task));
        var collection = new RequestCollection { DefaultTimeoutSeconds = 1 };
        collection.Requests.Add(new RequestItem { Name = "slow", Url = "https://example.test" });

        var report = await runner.RunAsync(collection);

        Assert.Contains("timed out after 1 seconds", Assert.Single(report.Entries).ErrorMessage);
    }
}
