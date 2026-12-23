#nullable enable
using System;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;

namespace Scv.Api.Infrastructure;

internal static class Mongo504Diagnostics
{
    internal static void Subscribe(ClusterBuilder cluster, ILogger logger, IHttpContextAccessor httpContextAccessor)
    {
        cluster.Subscribe<ConnectionOpeningEvent>(e =>
            Log("connection opening", e.ClusterId, e.OperationId, e.ConnectionId));
        cluster.Subscribe<ConnectionOpenedEvent>(e =>
            Log("connection opened", e.ClusterId, e.OperationId, e.ConnectionId, e.Duration));
        cluster.Subscribe<ConnectionOpeningFailedEvent>(e =>
            Log("connection opening failed", e.ClusterId, e.OperationId, e.ConnectionId, failureType: e.Exception.GetType().Name));
        cluster.Subscribe<ConnectionClosedEvent>(e =>
            Log("connection closed", e.ClusterId, e.OperationId, e.ConnectionId, e.Duration));
        cluster.Subscribe<ConnectionPoolCheckingOutConnectionEvent>(e =>
            Log("checkout started", e.ClusterId, e.OperationId, requestOperation: true));
        cluster.Subscribe<ConnectionPoolCheckedOutConnectionEvent>(e =>
            Log("checkout completed", e.ClusterId, e.OperationId, e.ConnectionId, e.Duration, requestOperation: true));
        cluster.Subscribe<ConnectionPoolCheckingOutConnectionFailedEvent>(e =>
            Log("checkout failed", e.ClusterId, e.OperationId, duration: e.Duration,
                failureType: e.Exception?.GetType().Name, reason: e.Reason.ToString(), requestOperation: true));
        cluster.Subscribe<ConnectionPoolCheckedInConnectionEvent>(e =>
            Log("connection returned", e.ClusterId, e.OperationId, e.ConnectionId, e.Duration, requestOperation: true));
        cluster.Subscribe<ConnectionPoolClearingEvent>(e => Log("pool clearing", e.ClusterId));
        cluster.Subscribe<ConnectionPoolClearedEvent>(e => Log("pool cleared", e.ClusterId));
        cluster.Subscribe<CommandStartedEvent>(e =>
            Log("command started", e.ConnectionId.ServerId.ClusterId, e.OperationId, e.ConnectionId,
                commandName: e.CommandName, driverRequestId: e.RequestId, requestOperation: true));
        cluster.Subscribe<CommandSucceededEvent>(e =>
            Log("command succeeded", e.ConnectionId.ServerId.ClusterId, e.OperationId, e.ConnectionId, e.Duration,
                commandName: e.CommandName, driverRequestId: e.RequestId, requestOperation: true));
        cluster.Subscribe<CommandFailedEvent>(e =>
            Log("command failed", e.ConnectionId.ServerId.ClusterId, e.OperationId, e.ConnectionId, e.Duration,
                commandName: e.CommandName, driverRequestId: e.RequestId, failureType: e.Failure.GetType().Name, requestOperation: true));

        void Log(string driverEvent, ClusterId clusterId, long? operationId = null, ConnectionId? connectionId = null,
            TimeSpan? duration = null, string? commandName = null, int? driverRequestId = null, string? failureType = null,
            string? reason = null, bool requestOperation = false)
        {
            if (!logger.IsEnabled(LogLevel.Debug))
            {
                return;
            }

            // Connection maintenance can run in the background, even if an HTTP context flowed into it.
            var context = requestOperation && operationId.HasValue ? httpContextAccessor.HttpContext : null;
            if (context != null && !Http504Diagnostics.Matches(context.Request))
            {
                return;
            }

            var traceIdentifier = context?.Features.Get<Http504Diagnostics.PipelineOutcome>() != null
                ? context.TraceIdentifier
                : null;
            logger.LogDebug("504 Diagnostic: MongoDB {DriverEvent} cluster {ClusterId} connection {ConnectionId} server connection {ServerConnectionId} operation {OperationId} driver request {DriverRequestId} command {CommandName} duration {ElapsedMilliseconds} ms failure {FailureType} reason {FailureReason} trace {TraceIdentifier}",
                driverEvent, clusterId.Value, connectionId?.LongLocalValue, connectionId?.LongServerValue, operationId,
                driverRequestId, commandName, duration?.TotalMilliseconds, failureType, reason, traceIdentifier);
        }
    }
}
