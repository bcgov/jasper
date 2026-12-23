using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Scv.Api.Infrastructure.Middleware;
using Scv.Core.Exceptions;
using Scv.Core.Helpers;
using Scv.Db.Models;
using Xunit;

namespace tests.api.Infrastructure.Middleware;

public class ErrorHandlingMiddlewareTests
{
    [Theory]
    [InlineData(typeof(UnsupportedDocumentFormatException), StatusCodes.Status415UnsupportedMediaType, DocumentConversionErrorCodes.FormatUnsupported)]
    [InlineData(typeof(UnprocessableDocumentException), StatusCodes.Status422UnprocessableEntity, DocumentConversionErrorCodes.ConversionFailed)]
    [InlineData(typeof(DocumentSizeLimitExceededException), StatusCodes.Status413PayloadTooLarge, DocumentConversionErrorCodes.SizeLimitExceeded)]
    [InlineData(typeof(DocumentConversionTimeoutException), StatusCodes.Status504GatewayTimeout, DocumentConversionErrorCodes.ConversionTimeout)]
    public async Task Invoke_MapsConversionExceptionsToExpectedHttpStatus(
        Type exceptionType,
        int expectedStatus,
        string expectedCode)
    {
        const string message = "This document format could not be converted for viewing.";
        var exception = (Exception)Activator.CreateInstance(exceptionType, message);
        var middleware = new ErrorHandlingMiddleware(
            _ => Task.FromException(exception),
            Mock.Of<IWebHostEnvironment>(),
            Mock.Of<ILogger<ErrorHandlingMiddleware>>(),
            Options.Create(new JsonOptions()));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.Invoke(context, null);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var response = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(message, response.RootElement.GetProperty("error").GetString());
        Assert.Equal(expectedCode, response.RootElement.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("type").ValueKind);
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("details").ValueKind);
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("stackTrace").ValueKind);
    }

    [Fact]
    public async Task Invoke_MapsUnexpectedConversionFailureTo500()
    {
        var middleware = new ErrorHandlingMiddleware(
            _ => Task.FromException(new Exception("unexpected converter failure")),
            Mock.Of<IWebHostEnvironment>(),
            Mock.Of<ILogger<ErrorHandlingMiddleware>>(),
            Options.Create(new JsonOptions()));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.Invoke(context, null);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
    }

    [Fact]
    public async Task Invoke_AuditRemainsPendingUntilPersistenceFailsAndLogsWithoutAuditContents()
    {
        const string traceIdentifier = "audit-trace";
        var context = new DefaultHttpContext { TraceIdentifier = traceIdentifier };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/cases";
        context.Request.QueryString = new QueryString("?private=not-logged");
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(CustomClaimTypes.PreferredUsername, "audit-user")]));
        var logger = new Mock<ILogger<ErrorHandlingMiddleware>>();
        logger.Setup(l => l.IsEnabled(LogLevel.Debug)).Returns(true);
        var middleware = new ErrorHandlingMiddleware(_ => Task.CompletedTask, Mock.Of<IWebHostEnvironment>(),
            logger.Object, Options.Create(new JsonOptions()));
        var pendingSave = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var db = new Mock<ScvDbContext>();
        db.Setup(d => d.AddAsync<Audit>(It.IsAny<Audit>(), CancellationToken.None))
            .Returns(default(ValueTask<EntityEntry<Audit>>));
        db.Setup(d => d.SaveChangesAsync(CancellationToken.None)).Returns(pendingSave.Task);

        var request = middleware.Invoke(context, db.Object);

        db.Verify(d => d.AddAsync<Audit>(It.IsAny<Audit>(), CancellationToken.None), Times.Once);
        db.Verify(d => d.SaveChangesAsync(CancellationToken.None), Times.Once);
        DiagnosticEvents().Should().ContainSingle().Which.Should().Contain("TraceIdentifier", traceIdentifier)
            .And.Contain("{OriginalFormat}", "504 Diagnostic: PostgreSQL audit started {TraceIdentifier}").And.HaveCount(2);
        var failure = new TimeoutException("private database failure");
        pendingSave.SetException(failure);
        Func<Task> complete = () => request;
        (await complete.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(failure);
        var events = DiagnosticEvents();
        events.Should().HaveCount(2);
        events[1].Should().HaveCount(4).And.Contain("TraceIdentifier", traceIdentifier).And.Contain("Outcome", "Exceptional")
            .And.Contain("{OriginalFormat}", "504 Diagnostic: PostgreSQL audit finished {TraceIdentifier} {ElapsedMilliseconds} ms {Outcome}");

        Dictionary<string, object>[] DiagnosticEvents() => logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log) && Equals(i.Arguments[0], LogLevel.Debug) && i.Arguments[3] == null)
            .Select(i => ((IEnumerable<KeyValuePair<string, object>>)i.Arguments[2]).ToDictionary(p => p.Key, p => p.Value))
            .ToArray();
    }
}
