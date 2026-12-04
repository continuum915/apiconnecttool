using System;
using System.Collections.Generic;
using System.Linq;
using ApiConnectTool.Models;
using ApiConnectTool.ViewModels;
using Xunit;

namespace ApiConnectTool.Tests.ViewModels;

/// <summary>The navigator's drag and drop rules, without any UI.</summary>
public class NavigatorDropPlannerTests
{
    // api: Users { Admin { deep } , u1, u2 }, Orders, r1, r2, r3     auth: login
    private readonly RequestCollection _api = new() { Name = "My API" };
    private readonly RequestCollection _auth = new() { Name = "Auth" };
    private readonly CollectionFolder _users = new() { Name = "Users", SortOrder = 0 };
    private readonly CollectionFolder _orders = new() { Name = "Orders", SortOrder = 1 };
    private readonly CollectionFolder _admin;
    private readonly CollectionFolder _deep;
    private readonly RequestItem _r1, _r2, _r3, _u1, _login;
    private readonly List<RequestCollection> _collections;

    public NavigatorDropPlannerTests()
    {
        _admin = new CollectionFolder { Name = "Admin", ParentFolderId = _users.Id };
        _deep = new CollectionFolder { Name = "Deep", ParentFolderId = _admin.Id };
        _api.Folders.Add(_users);
        _api.Folders.Add(_orders);
        _api.Folders.Add(_admin);
        _api.Folders.Add(_deep);
        _r1 = Add(_api, "r1", null, 0);
        _r2 = Add(_api, "r2", null, 1);
        _r3 = Add(_api, "r3", null, 2);
        _u1 = Add(_api, "u1", _users.Id, 0);
        _login = Add(_auth, "login", null, 0);
        _collections = [_api, _auth];
    }

    private static RequestItem Add(RequestCollection collection, string name, Guid? folderId, int order)
    {
        var request = new RequestItem { Name = name, FolderId = folderId, SortOrder = order };
        collection.Requests.Add(request);
        return request;
    }

    private DropPlan? Plan(object dragged, object target, DropPosition position) =>
        NavigatorDropPlanner.Plan(_collections, dragged, target, position);

    [Theory]
    [InlineData(0.1, DropPosition.Before)]
    [InlineData(0.6, DropPosition.After)]
    public void RequestOverRequest_SplitsTheRowInHalves(double fraction, DropPosition expected) =>
        Assert.Equal(expected, NavigatorDropPlanner.PositionFor(_r1, _r3, fraction));

    [Theory]
    [InlineData(0.1, DropPosition.Before)]
    [InlineData(0.5, DropPosition.Into)]
    [InlineData(0.9, DropPosition.After)]
    public void FolderOverFolder_SplitsTheRowInThirds(double fraction, DropPosition expected) =>
        Assert.Equal(expected, NavigatorDropPlanner.PositionFor(new FolderTreeNode(_orders), new FolderTreeNode(_users), fraction));

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.95)]
    public void RequestOverFolderOrCollection_AlwaysDropsInto(double fraction)
    {
        Assert.Equal(DropPosition.Into, NavigatorDropPlanner.PositionFor(_r1, new FolderTreeNode(_users), fraction));
        Assert.Equal(DropPosition.Into, NavigatorDropPlanner.PositionFor(_r1, new CollectionTreeNode(_auth), fraction));
    }

    [Fact]
    public void RequestBeforeOrAfterRequest_IndexCountsSiblingsWithoutTheDraggedOne()
    {
        Assert.Equal(new DropPlan(DropPosition.After, _api, null, 2), Plan(_r1, _r3, DropPosition.After));
        Assert.Equal(new DropPlan(DropPosition.Before, _api, null, 0), Plan(_r3, _r1, DropPosition.Before));
        Assert.Equal(new DropPlan(DropPosition.Before, _api, _users.Id, 0), Plan(_r2, _u1, DropPosition.Before));
    }

    [Fact]
    public void DropsThatChangeNothing_AreRefused()
    {
        Assert.Null(Plan(_r1, _r1, DropPosition.After));
        Assert.Null(Plan(_r1, _r2, DropPosition.Before));
        Assert.Null(Plan(_r2, _r1, DropPosition.After));
        Assert.Null(Plan(_u1, new FolderTreeNode(_users), DropPosition.Into));
        Assert.Null(Plan(_r1, new CollectionTreeNode(_api), DropPosition.Into));
        Assert.Null(Plan(_admin, _users, DropPosition.Into));
        Assert.Null(Plan(_users, new CollectionTreeNode(_api), DropPosition.Into));
        Assert.Null(Plan(_api, _auth, DropPosition.Before));
    }

    [Fact]
    public void RequestIntoFolderOrAnotherCollection_GoesToTheEnd()
    {
        Assert.Equal(new DropPlan(DropPosition.Into, _api, _deep.Id, int.MaxValue), Plan(_r1, new FolderTreeNode(_deep), DropPosition.Into));
        Assert.Equal(new DropPlan(DropPosition.Into, _auth, null, int.MaxValue), Plan(_r1, new CollectionTreeNode(_auth), DropPosition.Into));
    }

    [Fact]
    public void FolderIntoItselfOrItsOwnSubfolders_IsRefused()
    {
        Assert.Null(Plan(_users, _users, DropPosition.Into));
        Assert.Null(Plan(_users, _admin, DropPosition.Into));
        Assert.Null(Plan(_users, _deep, DropPosition.Into));
        Assert.Null(Plan(_users, _deep, DropPosition.Before));
    }

    [Fact]
    public void FolderNestsInsideAnotherFolder_OrMovesBesideOne()
    {
        Assert.Equal(new DropPlan(DropPosition.Into, _api, _orders.Id, int.MaxValue), Plan(_users, _orders, DropPosition.Into));
        Assert.Equal(new DropPlan(DropPosition.After, _api, null, 2), Plan(_admin, _orders, DropPosition.After));
        Assert.Equal(new DropPlan(DropPosition.After, _api, null, 1), Plan(_users, _orders, DropPosition.After));
    }

    [Fact]
    public void FolderOntoAnotherCollection_GoesToItsTopLevel()
    {
        Assert.Equal(new DropPlan(DropPosition.Into, _auth, null, int.MaxValue), Plan(_admin, new CollectionTreeNode(_auth), DropPosition.Into));
    }

    [Fact]
    public void FolderOntoRequest_AndCollectionOntoFolderOrRequest_AreRefused()
    {
        Assert.Null(Plan(_users, _r1, DropPosition.Into));
        Assert.Null(Plan(_api, _users, DropPosition.Before));
        Assert.Null(Plan(_api, _r1, DropPosition.After));
        Assert.Null(Plan(_r1, _users, DropPosition.Before));
    }

    [Fact]
    public void CollectionBeforeOrAfterCollection_Reorders()
    {
        Assert.Equal(new DropPlan(DropPosition.After, _auth, null, 1), Plan(_api, _auth, DropPosition.After));
        Assert.Equal(new DropPlan(DropPosition.Before, _api, null, 0), Plan(_auth, _api, DropPosition.Before));
    }
}
