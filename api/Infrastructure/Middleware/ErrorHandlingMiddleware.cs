using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using CSOCommon.Clients.JudicialServices;
using CSOCommon.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Db.Models;

namespace Scv.Api.Infrastructure.Middleware
{
    /// <summary>
    /// ErrorHandlingMiddleware class, provides a way to catch and handle unhandled errors in a generic way.
    /// </summary>
    /// <remarks>
    /// Creates a new instance of an ErrorHandlingMiddleware class, and initializes it with the specified arguments.
    /// </remarks>
    /// <param name="next"></param>
    /// <param name="env"></param>
    /// <param name="logger"></param>
    /// <param name="options"></param>
    public class ErrorHandlingMiddleware(RequestDelegate next, IWebHostEnvironment env, ILogger<ErrorHandlingMiddleware> logger, IOptions<JsonOptions> options)
    {
        #region Variables

        private readonly RequestDelegate _next = next;
        private readonly IWebHostEnvironment _env = env;
        private readonly ILogger<ErrorHandlingMiddleware> _logger = logger;
        private readonly JsonOptions _options = options.Value;

        #endregion Variables
        #region Constructors

        #endregion Constructors

        #region Methods

        /// <summary>
        /// Handle the exception if one occurs. Note this wont catch exceptions created from async Task functions.
        /// </summary>
        /// <param name="context"></param>
        /// <param name="db"></param>
        /// <returns></returns>
        public async Task Invoke(HttpContext context, ScvDbContext db)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                if (context.Features.Get<Http504Diagnostics.PipelineOutcome>() is { } pipeline)
                {
                    pipeline.Outcome = ex is OperationCanceledException ? "Cancelled" : "Exceptional";
                }
                await HandleExceptionAsync(context, ex);
            }
            finally
            {
                await AuditLog(context, db);
            }
        }

        private async Task AuditLog(HttpContext context, ScvDbContext db)
        {
            // May change this later, to include requests that aren't logged into keycloak.
            if (!string.IsNullOrEmpty(context.User.PreferredUsername()))
            {
                var traceIdentifier = Http504Diagnostics.GetTraceIdentifier(context, _logger);
                var start = 0L;
                if (traceIdentifier != null)
                {
                    _logger.LogDebug("504 Diagnostic: PostgreSQL audit started {TraceIdentifier}", traceIdentifier);
                    start = Stopwatch.GetTimestamp();
                }

                var outcome = "Exceptional";
                try
                {
                    var request = context.Request;
                    var jsonBody = "{}";
                    if (request.ContentType != null && request.ContentType.Contains("json"))
                    {
                        request.Body.Position = 0;
                        using var reader = new StreamReader(request.Body);
                        jsonBody = await reader.ReadToEndAsync();
                        request.Body.Position = 0;
                    }
                    var audit = new Audit
                    {
                        Created = DateTimeOffset.UtcNow,
                        Path = $"{request.Method} {request.GetEncodedPathAndQuery()}",
                        Action = $"{(request.RouteValues.ContainsKey("action") ? request.RouteValues["action"] : "")}",
                        JsonBody = jsonBody,
                        IpAddress = request.Headers.TryGetValue("X-Real-IP", out Microsoft.Extensions.Primitives.StringValues value) ? value.ToString() : "",
                        ResponseCode = context.Response?.StatusCode.ToString(),
                        UserId = context.User.PreferredUsername()
                    };
                    await db.AddAsync(audit);
                    await db.SaveChangesAsync();
                    outcome = "Completed";
                }
                catch (OperationCanceledException)
                {
                    outcome = "Cancelled";
                    throw;
                }
                finally
                {
                    if (traceIdentifier != null)
                    {
                        _logger.LogDebug("504 Diagnostic: PostgreSQL audit finished {TraceIdentifier} {ElapsedMilliseconds} ms {Outcome}",
                            traceIdentifier, Stopwatch.GetElapsedTime(start).TotalMilliseconds, outcome);
                    }
                }
            }
        }

        /// <summary>
        /// Handle the exception by returning an appropriate error message depending on type and environment.
        /// </summary>
        /// <param name="context"></param>
        /// <param name="ex"></param>
        /// <returns></returns>
        private async Task HandleExceptionAsync(HttpContext context, Exception ex)
        {
            var code = HttpStatusCode.InternalServerError;
            var message = "An unhandled error has occurred.";
            string? applicationErrorCode = null;

            switch (ex)
            {
                case SecurityTokenException _:
                    code = HttpStatusCode.Unauthorized;
                    message = "The authentication token is invalid.";
                    break;

                case KeyNotFoundException _:
                    code = HttpStatusCode.BadRequest;
                    message = "Item does not exist.";
                    _logger.LogDebug(ex, "Middleware caught unhandled exception.");
                    break;

                case NotAuthorizedException _:
                    code = HttpStatusCode.Forbidden;
                    message = "User is not authorized to perform this action.";
                    _logger.LogWarning(ex, "Authorization error: {ErrorMessage}", ex.Message);
                    break;

                case ConfigurationException _:
                    code = HttpStatusCode.InternalServerError;
                    message = "Application configuration details invalid or missing.";
                    _logger.LogError(ex, "Configuration error: {ErrorMessage}", ex.Message);
                    break;

                case NotFoundException _:
                    code = HttpStatusCode.NotFound;
                    message = ex.Message;
                    break;

                case BadRequestException _:
                case InvalidOperationException _:
                    code = HttpStatusCode.BadRequest;
                    message = ex.Message;
                    break;

                case UnsupportedDocumentFormatException _:
                    code = HttpStatusCode.UnsupportedMediaType;
                    message = ex.Message;
                    applicationErrorCode = DocumentConversionErrorCodes.FormatUnsupported;
                    break;

                case UnprocessableDocumentException _:
                    code = HttpStatusCode.UnprocessableEntity;
                    message = ex.Message;
                    applicationErrorCode = DocumentConversionErrorCodes.ConversionFailed;
                    break;

                case DocumentSizeLimitExceededException _:
                    code = HttpStatusCode.RequestEntityTooLarge;
                    message = ex.Message;
                    applicationErrorCode = DocumentConversionErrorCodes.SizeLimitExceeded;
                    break;

                case DocumentConversionTimeoutException _:
                    code = HttpStatusCode.GatewayTimeout;
                    message = ex.Message;
                    applicationErrorCode = DocumentConversionErrorCodes.ConversionTimeout;
                    break;

                case JCCommon.Clients.FileServices.ApiException exception:
                    code = HttpStatusCode.InternalServerError;
                    message = exception.Message;
                    _logger.LogError(ex, "{Message}", ex.Message);
                    break;

                case ApiException<APIError> exception:
                    code = (HttpStatusCode)exception.StatusCode;
                    _logger.LogError(ex, "CSO Client Failed with status: {Status} with detailed error: {Error}", exception.StatusCode, JsonSerializer.Serialize(exception.Result));
                    break;


                case JCCommon.Clients.LocationServices.ApiException:
                case JCCommon.Clients.LookupCodeServices.ApiException:
                    code = HttpStatusCode.InternalServerError;
                    message = ex.Message;
                    _logger.LogError(ex, "{Message}", ex.Message);
                    break;

                default:
                    _logger.LogError(ex, "Middleware caught unhandled exception.");
                    break;
            }

            if (!context.Response.HasStarted)
            {
                var result = JsonSerializer.Serialize(
                    new ErrorResponseModel(
                        _env,
                        ex,
                        message,
                        code: applicationErrorCode,
                        exposeExceptionDetails: applicationErrorCode is null),
                    _options.JsonSerializerOptions);
                context.Response.ContentType = "application/json";
                context.Response.StatusCode = (int)code;
                await context.Response.WriteAsync(result);
            }
            else
            {
                // Had to do this because odd errors were occurring when bearer tokens were failing.
                await context.Response.WriteAsync(string.Empty);
            }
        }

        #endregion Methods
    }
}
