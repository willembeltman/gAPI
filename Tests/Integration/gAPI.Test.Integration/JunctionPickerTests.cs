using gAPI.Core.Client.Razor;
using gAPI.Core.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class JunctionPickerTests
{
    [Fact]
    public async Task AvailableTargetsExcludeExistingLinks()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            ["ListLinked"] = (Func<int?, int?, string[]?, CancellationToken, Task<BaseListResponseT<Link>>>)
                ((_, _, _, _) => Task.FromResult(new BaseListResponseT<Link>
                {
                    Success = true, CanCreate = true, Response = [new(1, "Linked item")]
                })),
            ["ListTargets"] = (Func<int?, int?, string[]?, CancellationToken, Task<BaseListResponseT<Target>>>)
                ((_, _, _, _) => Task.FromResult(new BaseListResponseT<Target>
                {
                    Success = true, Response = [new(1, "Already linked, must not appear"), new(2, "Available item")]
                })),
            ["LinkTargetKey"] = (Func<Link, int>)(link => link.TargetId),
            ["TargetKey"] = (Func<Target, int>)(target => target.Id),
            ["LinkLabel"] = (Func<Link, string?>)(link => link.Name),
            ["TargetLabel"] = (Func<Target, string?>)(target => target.Name)
        });

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = await renderer.RenderComponentAsync<JunctionPicker<Link, Target, int>>(parameters);
            return result.ToHtmlString();
        });

        Assert.DoesNotContain("@onclick", html);
        Assert.Contains("Linked item", html);
        Assert.Contains("Available item", html);
        Assert.DoesNotContain("Already linked, must not appear", html);
    }

    private sealed record Link(int TargetId, string Name);
    private sealed record Target(int Id, string Name);
}
