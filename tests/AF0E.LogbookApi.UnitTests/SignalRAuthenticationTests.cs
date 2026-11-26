using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AF0E.LogbookApi.UnitTests;

public class SignalRAuthenticationTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData("/api/hubs/logbook", "?access_token=test-token", "test-token")]
    [InlineData("/api/hubs/logbook/negotiate", "?access_token=test-token", "test-token")]
    [InlineData("/api/hubs/logbook", "", null)]
    [InlineData("/api/hubs/logbook", "?access_token=", null)]
    [InlineData("/api/hubs/logbook-other", "?access_token=test-token", null)]
    [InlineData("/api/hubs/other", "?access_token=test-token", null)]
    [InlineData("/api/v1/logbook/qso", "?access_token=test-token", null)]
    public async Task QueryTokenIsReadOnlyForLogbookHub(string path, string query, string? expectedToken)
    {
        var options = factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = path;
        httpContext.Request.QueryString = new QueryString(query);
        var scheme = new Microsoft.AspNetCore.Authentication.AuthenticationScheme(
            JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));
        var context = new MessageReceivedContext(httpContext, scheme, options);

        await options.Events.MessageReceived(context);

        Assert.Equal(expectedToken, context.Token);
    }
}
