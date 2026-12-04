using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ApiConnectTool.Models;
using ApiConnectTool.ViewModels;
using Xunit;

namespace ApiConnectTool.Tests.ViewModels;

/// <summary>Moving and nesting folders, reordering collections, and drag and drop through the
/// collections panel.</summary>
public class CollectionsViewModelFolderMovingTests
{
    // api: Users { Admin { secret }, list }, Orders      auth: (empty)
    private readonly RequestCollection _api = new() { Name = "My API" };
    private readonly RequestCollection _auth = new() { Name = "Auth" };
    private readonly CollectionFolder _users = new() { Name = "Users", SortOrder = 0 };
    private readonly CollectionFolder _orders = new() { Name = "Orders", SortOrder = 1 };
    private readonly CollectionFolder _admin;
    private readonly RequestItem _list;
    private readonly RequestItem _secret;
    private readonly ObservableCollection<RequestCollection> _collections;
    private readonly CollectionsViewModel _vm;
    private int _persistCount;

    public CollectionsViewModelFolderMovingTests()
    {
        _admin = new CollectionFolder { Name = "Admin", ParentFolderId = _users.Id };
        _api.Folders.Add(_users);
        _api.Folders.Add(_orders);
        _api.Folders.Add(_admin);
        _list = new RequestItem { Name = "list", FolderId = _users.Id };
        _secret = new RequestItem { Name = "secret", FolderId = _admin.Id };
        _api.Requests.Add(_list);
        _api.Requests.Add(_secret);
        _collections = [_api, _auth];
        _vm = new CollectionsViewModel(_collections, persist: () => { _persistCount++; return true; });
    }

    private static List<string> FolderNames(RequestCollection collection, Guid? parentId) =>
        collection.Folders.Where(f => f.ParentFolderId == parentId).OrderBy(f => f.SortOrder).Select(f => f.Name).ToList();

    private CollectionTreeNode TreeNode(RequestCollection collection) => _vm.Tree.Single(node => node.Collection == collection);

    [Fact]
    public void MoveFolder_ToAnotherCollection_TakesItsSubfoldersAndRequestsAlong()
    {
        Assert.True(_vm.MoveFolder(_users, _auth, null, int.MaxValue));

        Assert.Equal(new[] { _orders }, _api.Folders);
        Assert.Empty(_api.Requests);
        Assert.Equal(new[] { _users, _admin }, _auth.Folders);
        Assert.Equal(new[] { _list, _secret }, _auth.Requests);
        Assert.Equal(_admin.Id, _secret.FolderId);
        Assert.Equal(new[] { "Orders" }, FolderNames(_api, null));
        Assert.Equal(0, _orders.SortOrder);
        var users = Assert.Single(TreeNode(_auth).Folders);
        Assert.Same(_secret, Assert.Single(Assert.Single(users.Folders).Requests));
        Assert.Equal(1, _persistCount);
    }

    [Fact]
    public void MoveFolder_IntoItsOwnSubfolder_IsRefusedAndChangesNothing()
    {
        Assert.False(_vm.MoveFolder(_users, _api, _admin.Id, 0));
        Assert.False(_vm.MoveFolder(_users, _api, _users.Id, 0));

        Assert.Null(_users.ParentFolderId);
        Assert.Equal(0, _persistCount);
    }

    [Fact]
    public void MoveFolder_NestsIntoAnotherFolder_AndRenumbersBothParents()
    {
        Assert.True(_vm.MoveFolder(_users, _api, _orders.Id, 0));

        Assert.Equal(new[] { "Orders" }, FolderNames(_api, null));
        Assert.Equal(0, _orders.SortOrder);
        Assert.Equal(new[] { "Users" }, FolderNames(_api, _orders.Id));
        var orders = Assert.Single(TreeNode(_api).Folders);
        Assert.Same(_users, Assert.Single(orders.Folders).Folder);
    }

    [Fact]
    public void MoveFolderUpAndDown_ReorderAmongSiblingFolders()
    {
        _vm.MoveFolderDownCommand.Execute(_users);
        Assert.Equal(new[] { "Orders", "Users" }, FolderNames(_api, null));

        _vm.MoveFolderDownCommand.Execute(_users);
        Assert.Equal(new[] { "Orders", "Users" }, FolderNames(_api, null));

        _vm.MoveFolderUpCommand.Execute(_users);
        Assert.Equal(new[] { "Users", "Orders" }, FolderNames(_api, null));
        Assert.Equal(new[] { _users, _orders }, TreeNode(_api).Folders.Select(node => node.Folder));
        Assert.Equal(2, _persistCount);
    }

    [Fact]
    public async Task MoveFolderTo_OffersEveryDestinationExceptTheFolderAndItsSubfolders()
    {
        IReadOnlyList<SaveDestination>? offered = null;
        SaveDestination? offeredCurrent = null;
        _vm.FolderMoveDestinationPromptHandler = (_, destinations, current) =>
        {
            offered = destinations;
            offeredCurrent = current;
            return Task.FromResult<SaveDestination?>(destinations.Single(d => d.DisplayPath == "My API / Orders"));
        };

        await _vm.MoveFolderToCommand.ExecuteAsync(_users);

        Assert.Equal(new[] { "My API", "My API / Orders", "Auth" }, offered!.Select(d => d.DisplayPath));
        Assert.Equal("My API", offeredCurrent!.DisplayPath);
        Assert.Equal(_orders.Id, _users.ParentFolderId);
    }

    [Fact]
    public void AddSubfolder_CreatesANestedFolderInRename()
    {
        IReadOnlyList<object>? revealed = null;
        _vm.NodeAdded += path => revealed = path;

        _vm.AddSubfolderCommand.Execute(_users);

        var added = _api.Folders.Single(f => f.ParentFolderId == _users.Id && f != _admin);
        Assert.Equal("New Folder", added.Name);
        Assert.Equal(1, added.SortOrder);
        Assert.True(added.IsEditing);
        Assert.Same(added, Assert.IsType<FolderTreeNode>(revealed![^1]).Folder);
    }

    [Fact]
    public void DuplicateFolder_CopiesItsSubfoldersAndRequestsRightAfterTheOriginal()
    {
        IReadOnlyList<object>? revealed = null;
        _vm.NodeAdded += path => revealed = path;

        _vm.DuplicateFolderCommand.Execute(_users);

        Assert.Equal(new[] { "Users", "Copy of Users", "Orders" }, FolderNames(_api, null));
        var copy = _api.Folders.Single(f => f.Name == "Copy of Users");
        var adminCopy = _api.Folders.Single(f => f.ParentFolderId == copy.Id);
        Assert.Equal("Admin", adminCopy.Name);
        Assert.NotEqual(_admin.Id, adminCopy.Id);
        var listCopy = _api.Requests.Single(r => r.FolderId == copy.Id);
        var secretCopy = _api.Requests.Single(r => r.FolderId == adminCopy.Id);
        Assert.Equal(("list", "secret"), (listCopy.Name, secretCopy.Name));
        Assert.NotEqual(_list.Id, listCopy.Id);
        Assert.Equal(_users.Id, _list.FolderId);
        Assert.Equal(_admin.Id, _secret.FolderId);
        Assert.Same(copy, Assert.IsType<FolderTreeNode>(revealed![^1]).Folder);
        Assert.Equal(1, _persistCount);
    }

    [Fact]
    public void DuplicateFolder_TwiceAndNested_GetsUniqueNamesAmongItsSiblings()
    {
        _vm.DuplicateFolderCommand.Execute(_users);
        _vm.DuplicateFolderCommand.Execute(_users);
        _vm.DuplicateFolderCommand.Execute(_admin);

        Assert.Equal(new[] { "Users", "Copy of Users 1", "Copy of Users", "Orders" }, FolderNames(_api, null));
        Assert.Equal(new[] { "Admin", "Copy of Admin" }, FolderNames(_api, _users.Id));
    }

    [Fact]
    public async Task DeleteNestedFolder_MovesItsContentsUpToItsParent()
    {
        _vm.DeleteConfirmationHandler = (_, _) => Task.FromResult(true);
        var child = new CollectionFolder { Name = "Child", ParentFolderId = _admin.Id };
        _api.Folders.Add(child);

        await _vm.DeleteFolderCommand.ExecuteAsync(_admin);

        Assert.Equal(_users.Id, _secret.FolderId);
        Assert.Equal(_users.Id, child.ParentFolderId);
    }

    [Fact]
    public void Drop_RequestOntoAFolderRow_MovesItInsideAndRevealsIt()
    {
        IReadOnlyList<object>? revealed = null;
        _vm.NodeAdded += path => revealed = path;
        var ordersNode = TreeNode(_api).Folders.Single(node => node.Folder == _orders);

        Assert.True(_vm.Drop(_list, ordersNode, 0.5));

        Assert.Equal(_orders.Id, _list.FolderId);
        Assert.Same(_list, revealed![^1]);
        Assert.Equal(1, _persistCount);
    }

    [Fact]
    public void Drop_CollectionAfterAnother_Reorders()
    {
        Assert.True(_vm.Drop(TreeNode(_api), TreeNode(_auth), 0.9));

        Assert.Equal(new[] { _auth, _api }, _collections);
        Assert.Equal(new[] { _auth, _api }, _vm.Tree.Select(node => node.Collection));
    }

    [Fact]
    public void Drop_ThatIsNotAllowed_ChangesNothing()
    {
        var adminNode = TreeNode(_api).Folders.Single(node => node.Folder == _users).Folders.Single();

        Assert.False(_vm.Drop(TreeNode(_api).Folders.Single(node => node.Folder == _users), adminNode, 0.5));

        Assert.Null(_users.ParentFolderId);
        Assert.Equal(0, _persistCount);
    }
}
