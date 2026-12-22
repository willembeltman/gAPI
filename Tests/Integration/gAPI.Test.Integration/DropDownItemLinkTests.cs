using gAPI.Core.Client.Razor;
using Xunit;

namespace gAPI.Test.Integration;

public class DropDownItemLinkTests
{
    [Fact]
    public void OnlyValidRouteAndSelectionProduceLinks()
    {
        var key = Guid.Parse("595f412d-8a3d-4c33-905e-e5e763d9005d");
        Assert.Equal($"/projects/edit/{key}", DropDownItemLink.Build<Guid>("/projects/edit/", key));
        Assert.Equal("/users/edit/13", DropDownItemLink.Build<int>("/users/edit", 13));
        Assert.Null(DropDownItemLink.Build<Guid>(null, key));
        Assert.Null(DropDownItemLink.Build<Guid>("/projects/edit", null));
        Assert.Null(DropDownItemLink.Build<Guid>("/projects/edit", Guid.Empty));
        Assert.Null(DropDownItemLink.Build<Guid>("//other.example", key));
        Assert.Null(DropDownItemLink.Build<Guid>("javascript:alert(1)", key));
    }
}
