using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ApiConnectTool.Models;
using ApiConnectTool.ViewModels;
using Xunit;

namespace ApiConnectTool.Tests.Views;

/// <summary>Dragging rows in the real sidebar with a simulated mouse, and clicking a request
/// row, which opens it on release only when no drag happened.</summary>
public class SidebarDragDropHeadlessTests
{
    private static SidebarHeadlessHarness Harness() =>
        new(collection => collection.Requests.Add(new RequestItem { Name = "Ping", SortOrder = 0 }));

    /// <summary>A point on <paramref name="item"/>'s row, <paramref name="fraction"/> of the
    /// way down it, in window coordinates.</summary>
    private static Point On(SidebarHeadlessHarness harness, TreeViewItem item, double fraction = 0.5)
    {
        var row = SidebarHeadlessHarness.Row(item);
        return row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height * fraction), harness.Window)!.Value;
    }

    private static void Settle(SidebarHeadlessHarness harness)
    {
        Dispatcher.UIThread.RunJobs();
        harness.Window.UpdateLayout();
    }

    [Fact]
    public Task ClickingARequestRow_OpensItOnRelease() => HeadlessSession.RunAsync(() =>
    {
        using var harness = Harness();
        var point = On(harness, harness.Request("Ping"));

        harness.Window.MouseDown(point, MouseButton.Left);
        Assert.Empty(harness.MainWindow.OpenRequests);

        harness.Window.MouseUp(point, MouseButton.Left);
        Assert.Equal("Ping", Assert.Single(harness.MainWindow.OpenRequests).Name);
    });

    [Fact]
    public Task DraggingARequestOntoAFolder_MovesItThereWithoutOpeningIt() => HeadlessSession.RunAsync(() =>
    {
        using var harness = Harness();
        var collection = harness.MainWindow.CollectionsPanel.Collections.Single();
        var ping = collection.Requests.Single(request => request.Name == "Ping");
        var start = On(harness, harness.Request("Ping"));
        var target = On(harness, harness.Folder("Orders"));

        harness.Window.MouseDown(start, MouseButton.Left);
        harness.Window.MouseMove(start + new Point(0, 10), RawInputModifiers.LeftMouseButton);
        harness.Window.MouseMove(target, RawInputModifiers.LeftMouseButton);
        harness.Window.MouseUp(target, MouseButton.Left);
        Settle(harness);

        Assert.Equal(collection.Folders.Single().Id, ping.FolderId);
        Assert.Empty(harness.MainWindow.OpenRequests);
        Assert.Same(ping, harness.MainWindow.CollectionsPanel.SelectedNode);
    });

    [Fact]
    public Task DraggingAFolderOntoAnotherFolder_NestsIt() => HeadlessSession.RunAsync(() =>
    {
        using var harness = new SidebarHeadlessHarness(collection =>
            collection.Folders.Add(new CollectionFolder { Name = "Archive", SortOrder = 1 }));
        var folders = harness.MainWindow.CollectionsPanel.Collections.Single().Folders;
        var orders = folders.Single(folder => folder.Name == "Orders");
        var archive = folders.Single(folder => folder.Name == "Archive");
        var start = On(harness, harness.Folder("Orders"));
        var target = On(harness, harness.Folder("Archive"));

        harness.Window.MouseDown(start, MouseButton.Left);
        harness.Window.MouseMove(target, RawInputModifiers.LeftMouseButton);
        harness.Window.MouseUp(target, MouseButton.Left);
        Settle(harness);

        Assert.Equal(archive.Id, orders.ParentFolderId);
        var parentItem = harness.Folder("Orders").FindAncestorOfType<TreeViewItem>();
        Assert.Same(archive, Assert.IsType<FolderTreeNode>(parentItem!.DataContext).Folder);
    });

    [Fact]
    public Task PressingEscapeDuringADrag_CancelsIt() => HeadlessSession.RunAsync(() =>
    {
        using var harness = Harness();
        var ping = harness.MainWindow.CollectionsPanel.Collections.Single().Requests.Single(request => request.Name == "Ping");
        var start = On(harness, harness.Request("Ping"));
        var target = On(harness, harness.Folder("Orders"));

        harness.Window.MouseDown(start, MouseButton.Left);
        harness.Window.MouseMove(target, RawInputModifiers.LeftMouseButton);
        harness.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        harness.Window.MouseUp(target, MouseButton.Left);
        Settle(harness);

        Assert.Null(ping.FolderId);
        Assert.Empty(harness.MainWindow.OpenRequests);
    });
}
