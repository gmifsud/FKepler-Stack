using Kepler.Calls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Core.Tests;

/// <summary>The example in the README that replaces Java's servlet filter.</summary>
public class HttpTagTests
{
    [Theory, Parity("KP-SRV-10")]
    [InlineData("?_kepler.tag=blue", "green", "blue")]
    [InlineData("?_kepler.tag=red", "green", "")]
    [InlineData("?_kepler.tag=blue,green", null, "")]
    [InlineData("?_kepler.tag=", "green", "green")]
    [InlineData("", "green", "green")]
    // None at all, whatever the settings say, as in Java
    [InlineData("", null, "")]
    public async Task A_web_request_chooses_the_tag_of_the_calls_that_it_causes(string query, string? header, string expected)
    {
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());
        string[] tags = ["blue", "green"];
        app.Use(async (http, next) =>
        {
            var tag = http.Request.Query["_kepler.tag"].ToString() is { Length: > 0 } inQuery ? inQuery : http.Request.Headers["_kepler.tag"].ToString();
            using (new CallContext { Tag = tags.Contains(tag) ? tag : "" }.Use())
            {
                await next(http);
            }
        });
        CallContext? seen = null;
        app.Run(_ =>
        {
            seen = CallContext.Current;
            return Task.CompletedTask;
        });
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString(query);
        if (header is not null)
        {
            http.Request.Headers["_kepler.tag"] = header;
        }

        await app.Build()(http);

        Assert.Equal(expected, seen!.Tag);
        Assert.Null(CallContext.Current.Tag);
    }
}
