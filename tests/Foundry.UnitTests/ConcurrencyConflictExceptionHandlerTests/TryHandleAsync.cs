using System.Text.Json;

using Foundry.WebApi;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.ConcurrencyConflictExceptionHandlerTests;

public sealed class TryHandleAsync : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection()
        .AddLogging()
        .AddProblemDetails()
        .BuildServiceProvider();

    public void Dispose()
    {
        _services.Dispose();
    }

    [Fact]
    public async Task AConcurrencyConflictIsAnsweredWithA409ProblemDetails()
    {
        // Arrange
        DefaultHttpContext context = NewContext();

        // Act
        bool handled = await NewHandler().TryHandleAsync(
            context,
            new DbUpdateConcurrencyException("The row changed."),
            TestContext.Current.CancellationToken);

        // Assert
        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        using JsonDocument body = await ReadBodyAsync(context);
        (body.RootElement.GetProperty("status").GetInt32(), body.RootElement.GetProperty("detail").GetString())
            .ShouldBe((409, "The resource changed while the request ran; reload and try again."));
    }

    [Fact]
    public async Task AnyOtherExceptionIsLeftToTheExistingPipeline()
    {
        // Arrange
        DefaultHttpContext context = NewContext();

        // Act
        bool handled = await NewHandler().TryHandleAsync(
            context,
            new InvalidOperationException("Something else failed."),
            TestContext.Current.CancellationToken);

        // Assert
        (handled, context.Response.StatusCode, context.Response.Body.Length)
            .ShouldBe((false, StatusCodes.Status200OK, 0L));
    }

    private ConcurrencyConflictExceptionHandler NewHandler() =>
        new(_services.GetRequiredService<IProblemDetailsService>());

    private DefaultHttpContext NewContext() =>
        new()
        {
            RequestServices = _services,
            Response = { Body = new MemoryStream() },
        };

    private static async Task<JsonDocument> ReadBodyAsync(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        return await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
    }
}
