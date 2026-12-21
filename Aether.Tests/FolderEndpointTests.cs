using System.Net;
using System.Net.Http.Json;
using Aether.Api;

namespace Aether.Tests;

// /api/v1/folders, through the real app's HTTP pipeline.
[Collection(AppCollection.Name)]
public sealed class FolderEndpointTests(AetherApp app)
{
    [Fact]
    public async Task A_folder_is_created_where_asked()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var response = await client.PostAsJsonAsync("/api/v1/folders", new { name = "  Recipes " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var recipes = await response.ReadAsync<FolderResponse>();
        Assert.Equal((null, "Recipes"), (recipes.ParentId, recipes.Name));

        var inside = await client.CreateFolderAsync("Cakes", recipes.Id);
        Assert.Equal(recipes.Id, inside.ParentId);
        Assert.Equal(["Cakes", "Recipes"], (await client.GetTreeAsync()).Folders.Select(f => f.Name));
    }

    [Fact]
    public async Task Without_a_name_it_is_called_new_folder()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var first = await client.PostAsJsonAsync("/api/v1/folders", new { });
        var second = await client.PostAsJsonAsync("/api/v1/folders", new { });

        Assert.Equal("New folder", (await first.ReadAsync<FolderResponse>()).Name);
        Assert.Equal("New folder 2", (await second.ReadAsync<FolderResponse>()).Name);
    }

    [Theory]
    [InlineData("Taken", "There is already a folder named “Taken” here.")]
    [InlineData("taken", "There is already a folder named “taken” here.")]
    [InlineData("a/b", "Names can't contain any of these: \\ / : * ? \" < > |")]
    [InlineData("   ", "A folder needs a name.")]
    [InlineData("Ends with.", "Names can't end with a full stop.")]
    public async Task A_name_that_breaks_a_rule_is_400_with_the_services_message(string name, string message)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        await client.CreateFolderAsync("Taken");

        var response = await client.PostAsJsonAsync("/api/v1/folders", new { name });

        Assert.Equal(message, await response.ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Single((await client.GetTreeAsync()).Folders);
    }

    [Fact]
    public async Task A_parent_that_doesnt_exist_is_400()
    {
        var user = await app.Database.AddUserAsync();

        var response = await app.CreateClientFor(user).PostAsJsonAsync("/api/v1/folders", new { name = "X", parentId = 999_999 });

        Assert.Equal("That folder doesn't exist any more.", await response.ErrorAsync(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Patch_renames()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Old");

        var response = await client.PatchAsJsonAsync($"/api/v1/folders/{folder.Id}", new { name = "New" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new FolderResponse(folder.Id, null, "New"), await response.ReadAsync<FolderResponse>());
    }

    [Fact]
    public async Task Patch_moves_into_a_folder_and_back_to_the_top()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var parent = await client.CreateFolderAsync("Parent");
        var child = await client.CreateFolderAsync("Child");

        var moved = await client.PatchAsJsonAsync($"/api/v1/folders/{child.Id}", new { move = new { folderId = parent.Id } });
        Assert.Equal(parent.Id, (await moved.ReadAsync<FolderResponse>()).ParentId);

        // "move": {} and "move": { "folderId": null } both mean the top level.
        var backToTop = await client.PatchAsJsonAsync($"/api/v1/folders/{child.Id}", new { move = new { } });
        Assert.Null((await backToTop.ReadAsync<FolderResponse>()).ParentId);
        await client.PatchAsJsonAsync($"/api/v1/folders/{child.Id}", new { move = new { folderId = parent.Id } });
        var explicitNull = await client.SendRawAsync(HttpMethod.Patch, $"/api/v1/folders/{child.Id}", "{\"move\":{\"folderId\":null}}");
        Assert.Null((await explicitNull.ReadAsync<FolderResponse>()).ParentId);
    }

    [Fact]
    public async Task Patch_renames_and_moves_in_one_go()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var target = await client.CreateFolderAsync("Target");
        await client.CreateFolderAsync("Plan", target.Id);
        var plan = await client.CreateFolderAsync("Plan");

        // "Plan" is taken in Target, but the same request renames it first.
        var response = await client.PatchAsJsonAsync($"/api/v1/folders/{plan.Id}", new { name = "Plan B", move = new { folderId = target.Id } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new FolderResponse(plan.Id, target.Id, "Plan B"), await response.ReadAsync<FolderResponse>());
    }

    [Fact]
    public async Task A_refused_move_undoes_the_rename_that_came_with_it()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var outer = await client.CreateFolderAsync("Outer");
        var inner = await client.CreateFolderAsync("Inner", outer.Id);

        var response = await client.PatchAsJsonAsync($"/api/v1/folders/{outer.Id}", new { name = "Renamed", move = new { folderId = inner.Id } });

        Assert.Equal("A folder can't be moved inside itself.", await response.ErrorAsync(HttpStatusCode.BadRequest));
        var tree = await client.GetTreeAsync();
        Assert.Equal(new FolderResponse(outer.Id, null, "Outer"), tree.Folders.Single(f => f.Id == outer.Id));
    }

    [Fact]
    public async Task Patch_with_nothing_to_change_is_400()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Same");

        await (await client.PatchAsJsonAsync($"/api/v1/folders/{folder.Id}", new { })).ErrorAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Delete_sends_the_folder_and_its_contents_to_the_trash()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Old stuff");
        await client.CreateNoteAsync("Inside", folder.Id);
        await client.UploadAsync("inside.txt", [1], folder.Id);

        var response = await client.DeleteAsync($"/api/v1/folders/{folder.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var tree = await client.GetTreeAsync();
        Assert.Empty(tree.Folders);
        Assert.Empty(tree.Notes);
        Assert.Empty(tree.Files);
        // A second time: it isn't a live folder any more.
        await (await client.DeleteAsync($"/api/v1/folders/{folder.Id}")).ErrorAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_unknown_folder_is_404()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        Assert.Equal("That folder doesn't exist.", await (await client.PatchAsJsonAsync("/api/v1/folders/999999", new { name = "X" })).ErrorAsync(HttpStatusCode.NotFound));
        await (await client.DeleteAsync("/api/v1/folders/999999")).ErrorAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Successful_changes_tell_open_tabs_and_refused_ones_dont()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        using var events = new VaultEventRecorder(app);

        var folder = await client.CreateFolderAsync("A");
        Assert.Equal(1, events.CountFor(user));
        await client.PatchAsJsonAsync($"/api/v1/folders/{folder.Id}", new { name = "B" });
        Assert.Equal(2, events.CountFor(user));
        await client.DeleteAsync($"/api/v1/folders/{folder.Id}");
        Assert.Equal(3, events.CountFor(user));

        // Refused: a broken rule, a missing folder, a missing token, a read.
        await client.CreateFolderAsync("Taken");
        Assert.Equal(4, events.CountFor(user));
        await client.PostAsJsonAsync("/api/v1/folders", new { name = "Taken" });
        await client.PatchAsJsonAsync("/api/v1/folders/999999", new { name = "X" });
        await client.DeleteAsync("/api/v1/folders/999999");
        await app.CreateClientFor(user, withAntiforgery: false).PostAsJsonAsync("/api/v1/folders", new { name = "Forged" });
        await client.GetTreeAsync();
        Assert.Equal(4, events.CountFor(user));
        Assert.True(events.AllWithoutSource);
    }
}
