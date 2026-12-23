#nullable enable
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Scv.Api.Infrastructure;

internal static class Http504Diagnostics
{
    internal static bool Matches(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) &&
        (request.Path == "/api/courtlist" ||
            request.Path == "/api/location" ||
            request.Path == "/api/dashboard/today" ||
            request.Path == "/api/dashboard/my-schedule" ||
            request.Path == "/api/cases");

    internal static string? GetTraceIdentifier(HttpContext? context, ILogger? logger) =>
        context != null && Matches(context.Request) && logger?.IsEnabled(LogLevel.Debug) == true
            ? context.TraceIdentifier
            : null;

    internal static Task<T> TimeAsync<T>(ILogger? logger, string? traceIdentifier, string operation,
        Func<Task<T>> invoke, Func<T, string>? getOutcome = null)
    {
        return traceIdentifier == null || logger == null ? invoke() : LogAsync(logger);

        async Task<T> LogAsync(ILogger diagnosticLogger)
        {
            diagnosticLogger.LogDebug("504 Diagnostic: {Operation} started {TraceIdentifier}", operation, traceIdentifier);
            var start = Stopwatch.GetTimestamp();
            var outcome = "Exceptional";
            try
            {
                var result = await invoke();
                outcome = getOutcome?.Invoke(result) ?? "Completed";
                return result;
            }
            catch (OperationCanceledException)
            {
                outcome = "Cancelled";
                throw;
            }
            finally
            {
                diagnosticLogger.LogDebug("504 Diagnostic: {Operation} finished {TraceIdentifier} {ElapsedMilliseconds} ms {Outcome}",
                    operation, traceIdentifier, Stopwatch.GetElapsedTime(start).TotalMilliseconds, outcome);
            }
        }
    }

    internal sealed class PipelineOutcome
    {
        internal string Outcome { get; set; } = "Completed";
    }
}
