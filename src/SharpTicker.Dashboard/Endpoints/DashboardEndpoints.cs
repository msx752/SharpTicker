using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SharpTicker.Dashboard.Authentication;
using SharpTicker.Dashboard.Hubs;
using SharpTicker.Dashboard.Infrastructure;
using SharpTicker.Utilities;
using SharpTicker.Utilities.Exceptions;
using SharpTicker.Utilities.Entities;
using SharpTicker.Utilities.Enums;
using SharpTicker.Utilities.Interfaces;
using SharpTicker.Utilities.Interfaces.Managers;

namespace SharpTicker.Dashboard.Endpoints;

#pragma warning disable IL2026
#pragma warning disable IL3050
public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints<TTimeTicker, TCronTicker>(this IEndpointRouteBuilder endpoints, DashboardOptionsBuilder config)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        // New authentication endpoints
        WithGroupNameIfSet(endpoints.MapGet("/api/auth/info", GetAuthInfo)
            .WithName("GetAuthInfo")
            .WithSummary("Get authentication configuration")
            .WithTags("SharpTicker Dashboard")
            .RequireCors("SharpTicker_Dashboard_CORS")
            .AllowAnonymous(), config);

        WithGroupNameIfSet(endpoints.MapPost("/api/auth/validate", ValidateAuth)
            .WithName("ValidateAuth")
            .WithSummary("Validate authentication credentials")
            .WithTags("SharpTicker Dashboard")
            .RequireCors("SharpTicker_Dashboard_CORS")
            .AllowAnonymous(), config);

        WithGroupNameIfSet(endpoints.MapGet("/auth/challenge", (DashboardOptionsBuilder dashboardOptions) => 
            dashboardOptions.Auth.Mode == AuthMode.Host ? Results.Challenge() : Results.Unauthorized())
            .ExcludeFromDescription()
            .AllowAnonymous(), config);
            
        var apiGroup = endpoints.MapGroup("/api").WithTags("SharpTicker Dashboard").RequireCors("SharpTicker_Dashboard_CORS");
        WithGroupNameIfSet(apiGroup, config);

        // Apply authentication if configured
        if (config.Auth.Mode == AuthMode.Host)
        {
            // For host authentication, use configured policy or default authorization
            if (!string.IsNullOrEmpty(config.Auth.HostAuthorizationPolicy))
            {
                apiGroup.RequireAuthorization(config.Auth.HostAuthorizationPolicy);
            }
            else
            {
                apiGroup.RequireAuthorization();
            }
        }
        // For other auth modes (Basic, Bearer, Custom), authentication is handled by AuthMiddleware
        // API endpoints are automatically protected when auth is enabled

        // Options endpoint
        apiGroup.MapGet("/options", GetOptions<TTimeTicker, TCronTicker>)
            .WithName("GetOptions")
            .WithSummary("Get dashboard options and status");

        // Time Tickers endpoints
        apiGroup.MapGet("/time-tickers", GetTimeTickers<TTimeTicker, TCronTicker>)
            .WithName("GetTimeTickers")
            .WithSummary("Get all time tickers");

        apiGroup.MapGet("/time-tickers/paginated", GetTimeTickersPaginated<TTimeTicker, TCronTicker>)
            .WithName("GetTimeTickersPaginated")
            .WithSummary("Get paginated time tickers");

        apiGroup.MapGet("/time-tickers/graph-data-range", GetTimeTickersGraphDataRange<TTimeTicker, TCronTicker>)
            .WithName("GetTimeTickersGraphDataRange")
            .WithSummary("Get time tickers graph data for specific date range");

        apiGroup.MapGet("/time-tickers/graph-data", GetTimeTickersGraphData<TTimeTicker, TCronTicker>)
            .WithName("GetTimeTickersGraphData")
            .WithSummary("Get time tickers graph data");

        apiGroup.MapPost("/time-ticker/add", CreateChainJobs<TTimeTicker, TCronTicker>)
            .WithName("CreateChainJobs")
            .WithSummary("Create chain jobs");

        apiGroup.MapPut("/time-ticker/update", UpdateTimeTicker<TTimeTicker, TCronTicker>)
            .WithName("UpdateTimeTicker")
            .WithSummary("Update time ticker");

        apiGroup.MapDelete("/time-ticker/delete", DeleteTimeTicker<TTimeTicker, TCronTicker>)
            .WithName("DeleteTimeTicker")
            .WithSummary("Delete time ticker");

        apiGroup.MapDelete("/time-ticker/delete-batch", DeleteTimeTickersBatch<TTimeTicker, TCronTicker>)
            .WithName("DeleteTimeTickersBatch")
            .WithSummary("Delete multiple time tickers");

        // Cron Tickers endpoints
        apiGroup.MapGet("/cron-tickers", GetCronTickers<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickers")
            .WithSummary("Get all cron tickers");

        apiGroup.MapGet("/cron-tickers/run-summary", GetCronRunSummary<TTimeTicker, TCronTicker>)
            .WithName("GetCronRunSummary")
            .WithSummary("Get the next run and the last run of the given cron tickers");

        apiGroup.MapGet("/cron-tickers/paginated", GetCronTickersPaginated<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickersPaginated")
            .WithSummary("Get paginated cron tickers");

        apiGroup.MapGet("/cron-tickers/graph-data-range", GetCronTickersGraphDataRange<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickersGraphDataRange")
            .WithSummary("Get cron tickers graph data for specific date range");

        apiGroup.MapGet("/cron-tickers/graph-data-range-id", GetCronTickersByIdGraphDataRange<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickersByIdGraphDataRange")
            .WithSummary("Get cron ticker graph data by ID for specific date range");

        apiGroup.MapGet("/cron-tickers/graph-data", GetCronTickersGraphData<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickersGraphData")
            .WithSummary("Get cron tickers graph data");

        apiGroup.MapGet("/cron-ticker-occurrences/{cronTickerId}", GetCronTickerOccurrences<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickerOccurrences")
            .WithSummary("Get cron ticker occurrences");

        apiGroup.MapGet("/cron-ticker-occurrences/{cronTickerId}/paginated", GetCronTickerOccurrencesPaginated<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickerOccurrencesPaginated")
            .WithSummary("Get paginated cron ticker occurrences");

        apiGroup.MapGet("/cron-ticker-occurrences/{cronTickerId}/graph-data", GetCronTickerOccurrencesGraphData<TTimeTicker, TCronTicker>)
            .WithName("GetCronTickerOccurrencesGraphData")
            .WithSummary("Get cron ticker occurrences graph data");

        apiGroup.MapPost("/cron-ticker/add", AddCronTicker<TTimeTicker, TCronTicker>)
            .WithName("AddCronTicker")
            .WithSummary("Add cron ticker");

        apiGroup.MapPut("/cron-ticker/update", UpdateCronTicker<TTimeTicker, TCronTicker>)
            .WithName("UpdateCronTicker")
            .WithSummary("Update cron ticker");

        apiGroup.MapPut("/cron-ticker/toggle", ToggleCronTicker<TTimeTicker, TCronTicker>)
            .WithName("ToggleCronTicker")
            .WithSummary("Toggle cron ticker enabled/disabled");

        apiGroup.MapPost("/cron-ticker/run", RunCronTickerOnDemand<TTimeTicker, TCronTicker>)
            .WithName("RunCronTickerOnDemand")
            .WithSummary("Run cron ticker on demand");

        apiGroup.MapDelete("/cron-ticker/delete", DeleteCronTicker<TTimeTicker, TCronTicker>)
            .WithName("DeleteCronTicker")
            .WithSummary("Delete cron ticker");

        apiGroup.MapDelete("/cron-ticker-occurrence/delete", DeleteCronTickerOccurrence<TTimeTicker, TCronTicker>)
            .WithName("DeleteCronTickerOccurrence")
            .WithSummary("Delete cron ticker occurrence");

        // Ticker operations
        apiGroup.MapPost("/ticker/cancel", CancelTicker<TTimeTicker, TCronTicker>)
            .WithName("CancelTicker")
            .WithSummary("Cancel ticker by ID");

        apiGroup.MapGet("/ticker-request/{id}", GetTickerRequest<TTimeTicker, TCronTicker>)
            .WithName("GetTickerRequest")
            .WithSummary("Get ticker request by ID");

        apiGroup.MapGet("/ticker-functions", GetTickerFunctions<TTimeTicker, TCronTicker>)
            .WithName("GetTickerFunctions")
            .WithSummary("Get available ticker functions");

        // Host operations
        apiGroup.MapGet("/ticker-host/next-ticker", GetNextTicker<TTimeTicker, TCronTicker>)
            .WithName("GetNextTicker")
            .WithSummary("Get next planned ticker");

        apiGroup.MapPost("/ticker-host/stop", StopTickerHost<TTimeTicker, TCronTicker>)
            .WithName("StopTickerHost")
            .WithSummary("Stop ticker host");

        apiGroup.MapPost("/ticker-host/start", StartTickerHost<TTimeTicker, TCronTicker>)
            .WithName("StartTickerHost")
            .WithSummary("Start ticker host");

        apiGroup.MapPost("/ticker-host/restart", RestartTickerHost<TTimeTicker, TCronTicker>)
            .WithName("RestartTickerHost")
            .WithSummary("Restart ticker host");

        apiGroup.MapGet("/ticker-host/status", GetTickerHostStatus<TTimeTicker, TCronTicker>)
            .WithName("GetTickerHostStatus")
            .WithSummary("Get ticker host status");

        // Statistics endpoints
        apiGroup.MapGet("/ticker/statuses/get-last-week", GetLastWeekJobStatus<TTimeTicker, TCronTicker>)
            .WithName("GetLastWeekJobStatus")
            .WithSummary("Get last week job statuses");

        apiGroup.MapGet("/ticker/statuses/get", GetJobStatuses<TTimeTicker, TCronTicker>)
            .WithName("GetJobStatuses")
            .WithSummary("Get overall job statuses");

        apiGroup.MapGet("/ticker/machine/jobs", GetMachineJobs<TTimeTicker, TCronTicker>)
            .WithName("GetMachineJobs")
            .WithSummary("Get machine jobs");

        // SignalR Hub - authentication handled in hub OnConnectedAsync
        endpoints.MapHub<SharpTickerNotificationHub>($"/ticker-notification-hub")
            .AllowAnonymous();

    }
    #region Endpoint Handlers

    private static IEndpointConventionBuilder WithGroupNameIfSet(IEndpointConventionBuilder builder, DashboardOptionsBuilder config)
    {
        if (!string.IsNullOrWhiteSpace(config.GroupName))
        {
            builder.WithGroupName(config.GroupName);
        }

        return builder;
    }

    private static Task WriteJson<T>(HttpContext context, T value, JsonSerializerOptions options)
    {
        return Results.Json(value, options.GetTypeInfo(typeof(T))).ExecuteAsync(context);
    }

    /// <summary>
    /// Writes tickers with the children left out that the user may not see (see <c>VisibilityScope.HiddenChildIds</c>).
    /// The tickers are not changed: the answer is written from a copy, because a store can hand out the instances it keeps.
    /// </summary>
    private static Task WriteJsonWithoutHiddenChildren<T>(HttpContext context, T value, HashSet<Guid> hiddenChildIds, JsonSerializerOptions options)
    {
        if (hiddenChildIds.Count == 0)
            return WriteJson(context, value, options);

        var node = JsonSerializer.SerializeToNode(value, options.GetTypeInfo(typeof(T)));
        DropHiddenChildren(node, hiddenChildIds);
        return Results.Content(node?.ToJsonString() ?? "null", "application/json").ExecuteAsync(context);
    }

    private static void DropHiddenChildren(System.Text.Json.Nodes.JsonNode? node, HashSet<Guid> hiddenChildIds)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonArray array:
                foreach (var item in array)
                    DropHiddenChildren(item, hiddenChildIds);
                break;
            case System.Text.Json.Nodes.JsonObject obj:
                if (obj["children"] is System.Text.Json.Nodes.JsonArray children)
                {
                    for (var i = children.Count - 1; i >= 0; i--)
                    {
                        if (children[i] is System.Text.Json.Nodes.JsonObject child
                            && child["id"] is System.Text.Json.Nodes.JsonValue id
                            && id.TryGetValue<string>(out var text)
                            && Guid.TryParse(text, out var childId)
                            && hiddenChildIds.Contains(childId))
                            children.RemoveAt(i);
                    }
                }

                foreach (var property in obj.ToList())
                    DropHiddenChildren(property.Value, hiddenChildIds);
                break;
        }
    }

    /// <summary>The cron id itself when the signed-in user may see that cron, otherwise an id that no cron has.</summary>
    private static Task<Guid> VisibleCron<TTimeTicker, TCronTicker>(HttpContext context, Guid id, System.Threading.CancellationToken cancellationToken)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
        => VisibilityScope<TTimeTicker, TCronTicker>.For(context).VisibleCronTickerIdAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), id, cancellationToken);

    /// <summary>The first function of the ticker or of any child, at any depth, that the user may not use.</summary>
    private static string? FirstHiddenFunction<TTimeTicker, TCronTicker>(VisibilityScope<TTimeTicker, TCronTicker> scope, TTimeTicker? ticker)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        if (ticker == null)
            return null;

        if (ticker.Function is { } function && !scope.CanSeeFunction(function))
            return function;

        return ticker.Children?.Select(child => FirstHiddenFunction(scope, child)).FirstOrDefault(found => found != null);
    }

    // The ids come from the server and not from the body. Fresh ids, not empty ones: the manager only makes the id of the
    // first ticker, and a store that keys its tickers by id (the in-memory one) would keep a single child of an empty id.
    private static void GiveNewIds<TTimeTicker>(TTimeTicker? ticker) where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    {
        if (ticker == null)
            return;

        ticker.Id = Guid.NewGuid();
        foreach (var child in ticker.Children ?? Array.Empty<TTimeTicker>())
            GiveNewIds(child);
    }

    private const string HiddenParentMessage = "You are not allowed to put a ticker under a ticker you cannot see";

    private static string HiddenFunctionMessage(string function) => $"You are not allowed to use the function '{function}'";

    private static async Task GetAuthInfo(HttpContext context)
    {
        var authService = context.RequestServices.GetRequiredService<IAuthService>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        var authInfo = authService.GetAuthInfo();

        var response = new AuthInfoResponse
        {
            Mode = authInfo.Mode.ToString().ToLower(),
            Enabled = authInfo.IsEnabled,
            SessionTimeout = authInfo.SessionTimeoutMinutes
        };

        await WriteJson(context, response, dashboardOptions.DashboardJsonOptions);
    }

    /// <summary>
    /// The text a failed action reports, and the log entry that keeps the details on the server. A validation error,
    /// such as an invalid cron expression, is logged as a warning and its message goes into the response, because it
    /// is written for the person who made the request. The message of any other exception can hold internal details,
    /// so it is only logged, as an error with the exception, and stays out of the response.
    /// </summary>
    private static string FailureMessage(HttpContext context, string message, Exception exception)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DashboardEndpoints));

        if (exception is TickerValidatorException)
        {
            logger.LogWarning("SharpTicker Dashboard request refused: {Action} - {Error}", message, exception.Message);
            return $"{message}: {exception.Message}";
        }

        if (exception != null)
            logger.LogError(exception, "SharpTicker Dashboard request failed: {Action} - {Error}", message, exception.Message);

        return message;
    }

    private static async Task ValidateAuth(HttpContext context)
    {
        var authService = context.RequestServices.GetRequiredService<IAuthService>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        var authResult = await authService.AuthenticateAsync(context);

        if (authResult.IsAuthenticated)
        {
            await WriteJson(context, new AuthValidateResponse
            {
                Authenticated = true,
                Username = authResult.Username,
                Message = "Authentication successful"
            }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        if (dashboardOptions.Auth.Mode == AuthMode.Host)
        {
            await context.ChallengeAsync();
            return;
        }

        context.Response.StatusCode = 401;
    }


    private static async Task GetOptions<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var executionContext = context.RequestServices.GetRequiredService<TickerExecutionContext>();
        var schedulerOptions = context.RequestServices.GetRequiredService<SchedulerOptionsBuilder>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        await WriteJson(context, new DashboardOptionsResponse
        {
            MaxConcurrency = schedulerOptions.MaxConcurrency,
            IdleWorkerTimeOut = schedulerOptions.IdleWorkerTimeOut,
            CurrentMachine = schedulerOptions.NodeIdentifier,
            LastHostExceptionMessage = executionContext.LastHostExceptionMessage,
            SchedulerTimeZone = ToIanaTimeZoneId(schedulerOptions.SchedulerTimeZone)
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTimeTickers<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        var result = await repository.GetTimeTickersAsync(cancellationToken, visibility: scope.Filter);
        await WriteJsonWithoutHiddenChildren(context, result, scope.HiddenChildIds(result), dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTimeTickersPaginated<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        int.TryParse(context.Request.Query["pageNumber"].ToString(), out var pageNumber);
        if (pageNumber < 1) pageNumber = 1;
        int.TryParse(context.Request.Query["pageSize"].ToString(), out var pageSize);
        if (pageSize < 1) pageSize = 20;

        TickerStatus? status = Enum.TryParse<TickerStatus>(context.Request.Query["status"].ToString(), ignoreCase: true, out var parsedStatus)
            ? parsedStatus
            : null;
        var search = context.Request.Query["search"].ToString();

        var (from, to) = ReadTimeWindow(context);

        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        var result = await repository.GetTimeTickersPaginatedAsync(pageNumber, pageSize, status, search, cancellationToken, visibility: scope.Filter, from: from, to: to);
        await WriteJsonWithoutHiddenChildren(context, result, scope.HiddenChildIds(result.Items), dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTimeTickersGraphDataRange<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        if (!int.TryParse(context.Request.Query["pastDays"].ToString(), out var pastDays))
            pastDays = -3;
        if (!int.TryParse(context.Request.Query["futureDays"].ToString(), out var futureDays))
            futureDays = 3;

        var result = await repository.GetTimeTickersGraphSpecificDataAsync(pastDays, futureDays, cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTimeTickersGraphData<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var result = await repository.GetTimeTickerFullDataAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task CreateChainJobs<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var timeTickerManager = context.RequestServices.GetRequiredService<ITimeTickerManager<TTimeTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var timeZoneId = context.Request.Query["timeZoneId"].ToString();

        // Read the raw JSON from request body
        using var reader = new StreamReader(context.Request.Body);
        var jsonString = await reader.ReadToEndAsync(cancellationToken);

        // Use Dashboard-specific JSON options
        var chainRoot = (TTimeTicker)JsonSerializer.Deserialize(jsonString, dashboardOptions.DashboardJsonOptions.GetTypeInfo(typeof(TTimeTicker)));

        // Every time in the chain is read in the given time zone, the children's and grandchildren's as the root's (#81).
        if (chainRoot != null && !string.IsNullOrEmpty(timeZoneId))
            ReadChainTimesInTimeZone(chainRoot, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        if (FirstHiddenFunction(scope, chainRoot) is { } hidden)
        {
            await WriteJson(context, new ActionResponseWithId { Success = false, Message = HiddenFunctionMessage(hidden) }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        if (chainRoot != null && await scope.NamesAHiddenParentAsync(
                context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), chainRoot, null, cancellationToken))
        {
            await WriteJson(context, new ActionResponseWithId { Success = false, Message = HiddenParentMessage }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        // An id in the body would let an add replace a ticker that already has it (the Redis store overwrites), so
        // with a rule the ids are made here.
        if (scope.HasRule)
            GiveNewIds(chainRoot);

        var result = await timeTickerManager.AddAsync(chainRoot, cancellationToken);

        await WriteJson(context, new ActionResponseWithId
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Chain jobs created successfully" : FailureMessage(context, "Failed to create chain jobs", result.Exception),
            TickerId = result.Result?.Id
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static void ReadChainTimesInTimeZone<TTimeTicker>(TTimeTicker ticker, TimeZoneInfo tz)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    {
        if (ticker.ExecutionTime is DateTime executionTime)
        {
            var unspecified = DateTime.SpecifyKind(executionTime, DateTimeKind.Unspecified);
            var utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
            ticker.ExecutionTime = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }

        if (ticker.Children == null)
            return;

        foreach (var child in ticker.Children)
        {
            if (child != null)
                ReadChainTimesInTimeZone(child, tz);
        }
    }

    private static async Task UpdateTimeTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var timeTickerManager = context.RequestServices.GetRequiredService<ITimeTickerManager<TTimeTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());
        var timeZoneId = context.Request.Query["timeZoneId"].ToString();

        // Read the raw JSON from request body
        using var reader = new StreamReader(context.Request.Body);
        var jsonString = await reader.ReadToEndAsync(cancellationToken);

        // Use Dashboard-specific JSON options
        var timeTicker = (TTimeTicker)JsonSerializer.Deserialize(jsonString, dashboardOptions.DashboardJsonOptions.GetTypeInfo(typeof(TTimeTicker)));

        // Ensure the ID matches. A ticker the user may not see is updated as one that does not exist.
        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        timeTicker.Id = await scope.VisibleTimeTickerIdAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), id, cancellationToken);

        if (FirstHiddenFunction(scope, timeTicker) is { } hidden)
        {
            await WriteJson(context, new ActionResponse { Success = false, Message = HiddenFunctionMessage(hidden) }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        if (timeTicker.ExecutionTime is DateTime executionTime && !string.IsNullOrEmpty(timeZoneId))
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            var unspecified = DateTime.SpecifyKind(executionTime, DateTimeKind.Unspecified);
            var utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
            timeTicker.ExecutionTime = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }

        // The body must not reach other tickers: with a rule the children in it are dropped, because editing one ticker
        // never changes its children and a child with the id of a ticker the user cannot see would be written too.
        var provider = context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
        TTimeTicker stored = null;
        if (scope.TimeTickers != null)
        {
            timeTicker.Children = new List<TTimeTicker>();

            // ParentId can be set from the body, so it may not move the ticker under one the user cannot see
            stored = await provider.GetTimeTickerById(timeTicker.Id, cancellationToken);
            if (await scope.NamesAHiddenParentAsync(provider, timeTicker, stored?.ParentId, cancellationToken))
            {
                await WriteJson(context, new ActionResponse { Success = false, Message = HiddenParentMessage }, dashboardOptions.DashboardJsonOptions);
                return;
            }
        }

        // The properties of the application's own type that the body does not send keep their stored values
        if (OwnPropertiesOfStoredRow<TTimeTicker>.Properties.Length > 0)
        {
            stored ??= await provider.GetTimeTickerById(timeTicker.Id, cancellationToken);
            OwnPropertiesOfStoredRow<TTimeTicker>.KeepTheOnesTheBodyDoesNotSend(timeTicker, stored, jsonString, dashboardOptions.DashboardJsonOptions);
        }

        var result = await timeTickerManager.UpdateAsync(timeTicker, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Time ticker updated successfully" : FailureMessage(context, "Failed to update time ticker", result.Exception)
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task DeleteTimeTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var timeTickerManager = context.RequestServices.GetRequiredService<ITimeTickerManager<TTimeTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        id = await VisibilityScope<TTimeTicker, TCronTicker>.For(context).VisibleTimeTickerIdAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), id, cancellationToken);

        var result = await timeTickerManager.DeleteAsync(id, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Time ticker deleted successfully" : "Failed to delete time ticker"
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task DeleteTimeTickersBatch<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var timeTickerManager = context.RequestServices.GetRequiredService<ITimeTickerManager<TTimeTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        // Read body as Guid[]
        using var reader = new StreamReader(context.Request.Body);
        var jsonString = await reader.ReadToEndAsync(cancellationToken);
        var ids = (Guid[])JsonSerializer.Deserialize(jsonString, dashboardOptions.DashboardJsonOptions.GetTypeInfo(typeof(Guid[])));

        var idList = ids is { Length: > 0 } ? new List<Guid>(ids) : new List<Guid>();
        idList = await VisibilityScope<TTimeTicker, TCronTicker>.For(context).VisibleTimeTickerIdsAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), idList, cancellationToken);
        var result = await timeTickerManager.DeleteBatchAsync(idList, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Time tickers deleted successfully" : "Failed to delete time tickers"
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickers<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var result = await repository.GetCronTickersAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickersPaginated<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        int.TryParse(context.Request.Query["pageNumber"].ToString(), out var pageNumber);
        if (pageNumber < 1) pageNumber = 1;
        int.TryParse(context.Request.Query["pageSize"].ToString(), out var pageSize);
        if (pageSize < 1) pageSize = 20;

        // Only the crons that are enabled (true) or disabled (false); anything else lists all of them
        bool? isEnabled = bool.TryParse(context.Request.Query["isEnabled"].ToString(), out var parsedEnabled) ? parsedEnabled : null;

        var result = await repository.GetCronTickersPaginatedAsync(pageNumber, pageSize, cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter, isEnabled: isEnabled);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    // The table asks for the crons on the page it shows, so the answer is bounded by the page size.
    private const int MaxRunSummaryIds = 200;

    private static async Task GetCronRunSummary<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var provider = context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var ids = context.Request.Query["ids"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(text => Guid.TryParse(text, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(MaxRunSummaryIds)
            .ToList(); // a List, not an array: with C# 14 Contains on an array binds to the span overload, which EF cannot translate on net8

        var query = provider.CronTickersQuery().AsNoTracking().Where(x => ids.Contains(x.Id));
        if (VisibilityScope<TTimeTicker, TCronTicker>.For(context).CronTickers is { } visibleCrons)
            query = query.Where(visibleCrons);

        var crons = ids.Count == 0
            ? Array.Empty<TCronTicker>()
            : await query.ToArrayAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var summaries = new List<CronRunSummary>(crons.Length);
        foreach (var cron in crons)
        {
            var latest = (await provider.CronTickerOccurrencesQuery()
                .AsNoTracking()
                .Where(x => x.CronTickerId == cron.Id && x.ExecutedAt != null)
                .OrderByDescending(x => x.ExecutedAt)
                .Take(1)
                .ToArrayAsync(cancellationToken)).FirstOrDefault();

            var next = cron.IsEnabled ? CronScheduleCache.GetNextOccurrenceOrDefault(cron.Expression, now) : null;

            summaries.Add(new CronRunSummary
            {
                Id = cron.Id,
                NextRun = next is { } n ? DateTime.SpecifyKind(n, DateTimeKind.Utc) : null,
                LastRun = latest?.ExecutedAt is { } executedAt ? DateTime.SpecifyKind(executedAt, DateTimeKind.Utc) : null,
                LastStatus = latest?.Status,
                LastOccurrenceId = latest?.Id,
            });
        }

        await WriteJson(context, summaries.ToArray(), dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickersGraphDataRange<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        if (!int.TryParse(context.Request.Query["pastDays"].ToString(), out var pastDays))
            pastDays = -3;
        if (!int.TryParse(context.Request.Query["futureDays"].ToString(), out var futureDays))
            futureDays = 3;

        var result = await repository.GetCronTickersGraphSpecificDataAsync(pastDays, futureDays, cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickersByIdGraphDataRange<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var id = Guid.Parse(context.Request.Query["id"].ToString());
        if (!int.TryParse(context.Request.Query["pastDays"].ToString(), out var pastDays))
            pastDays = -3;
        if (!int.TryParse(context.Request.Query["futureDays"].ToString(), out var futureDays))
            futureDays = 3;

        id = await VisibleCron<TTimeTicker, TCronTicker>(context, id, cancellationToken);
        var result = await repository.GetCronTickersGraphSpecificDataByIdAsync(id, pastDays, futureDays, cancellationToken);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickersGraphData<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var result = await repository.GetCronTickerFullDataAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickerOccurrences<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var cronTickerId = Guid.Parse(context.Request.RouteValues["cronTickerId"]?.ToString()!);

        cronTickerId = await VisibleCron<TTimeTicker, TCronTicker>(context, cronTickerId, cancellationToken);
        var result = await repository.GetCronTickersOccurrencesAsync(cronTickerId, cancellationToken);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetCronTickerOccurrencesPaginated<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var cronTickerId = Guid.Parse(context.Request.RouteValues["cronTickerId"]?.ToString()!);

        int.TryParse(context.Request.Query["pageNumber"].ToString(), out var pageNumber);
        if (pageNumber < 1) pageNumber = 1;
        int.TryParse(context.Request.Query["pageSize"].ToString(), out var pageSize);
        if (pageSize < 1) pageSize = 20;

        // An optional status (its name, any case) lists only the runs that ended so; an unknown one is ignored.
        TickerStatus? status = Enum.TryParse<TickerStatus>(context.Request.Query["status"].ToString(), ignoreCase: true, out var parsedStatus)
            && Enum.IsDefined(parsedStatus)
            ? parsedStatus
            : null;

        var (from, to) = ReadTimeWindow(context);

        cronTickerId = await VisibleCron<TTimeTicker, TCronTicker>(context, cronTickerId, cancellationToken);
        var result = await repository.GetCronTickersOccurrencesPaginatedAsync(cronTickerId, pageNumber, pageSize, status, cancellationToken, from, to);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    /// <summary>
    /// The optional planned-time window of a list (from and to, ISO 8601). A time without a zone is taken as UTC; a value
    /// that does not parse leaves that side open. From is included, to is not.
    /// </summary>
    internal static (DateTime? From, DateTime? To) ReadTimeWindow(HttpContext context)
    {
        static DateTime? Read(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
                ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
                : null;

        return (Read(context.Request.Query["from"].ToString()), Read(context.Request.Query["to"].ToString()));
    }

    private static async Task GetCronTickerOccurrencesGraphData<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var cronTickerId = Guid.Parse(context.Request.RouteValues["cronTickerId"]?.ToString()!);

        cronTickerId = await VisibleCron<TTimeTicker, TCronTicker>(context, cronTickerId, cancellationToken);
        var result = await repository.GetCronTickersOccurrencesGraphDataAsync(cronTickerId, cancellationToken);
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task AddCronTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var cronTickerManager = context.RequestServices.GetRequiredService<ICronTickerManager<TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        // Read the raw JSON from request body
        using var reader = new StreamReader(context.Request.Body);
        var jsonString = await reader.ReadToEndAsync(cancellationToken);

        // Use Dashboard-specific JSON options
        var cronTicker = (TCronTicker)JsonSerializer.Deserialize(jsonString, dashboardOptions.DashboardJsonOptions.GetTypeInfo(typeof(TCronTicker)));

        if (cronTicker?.Function is { } addedFunction && !VisibilityScope<TTimeTicker, TCronTicker>.For(context).CanSeeFunction(addedFunction))
        {
            await WriteJson(context, new ActionResponseWithId { Success = false, Message = HiddenFunctionMessage(addedFunction) }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        if (VisibilityScope<TTimeTicker, TCronTicker>.For(context).HasRule && cronTicker != null)
            cronTicker.Id = Guid.Empty;

        var result = await cronTickerManager.AddAsync(cronTicker, cancellationToken);

        await WriteJson(context, new ActionResponseWithId
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Cron ticker added successfully" : FailureMessage(context, "Failed to add cron ticker", result.Exception),
            TickerId = result.Result?.Id
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task UpdateCronTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var cronTickerManager = context.RequestServices.GetRequiredService<ICronTickerManager<TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        // Read the raw JSON from request body
        using var reader = new StreamReader(context.Request.Body);
        var jsonString = await reader.ReadToEndAsync(cancellationToken);

        // Use Dashboard-specific JSON options
        var cronTicker = (TCronTicker)JsonSerializer.Deserialize(jsonString, dashboardOptions.DashboardJsonOptions.GetTypeInfo(typeof(TCronTicker)));

        // Ensure the ID matches. A cron the user may not see is updated as one that does not exist.
        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        cronTicker.Id = await scope.VisibleCronTickerIdAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), id, cancellationToken);

        if (cronTicker.Function is { } updatedFunction && !scope.CanSeeFunction(updatedFunction))
        {
            await WriteJson(context, new ActionResponse { Success = false, Message = HiddenFunctionMessage(updatedFunction) }, dashboardOptions.DashboardJsonOptions);
            return;
        }

        // The properties of the application's own type that the body does not send keep their stored values
        if (OwnPropertiesOfStoredRow<TCronTicker>.Properties.Length > 0)
        {
            var stored = await context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>()
                .GetCronTickerById(cronTicker.Id, cancellationToken);
            OwnPropertiesOfStoredRow<TCronTicker>.KeepTheOnesTheBodyDoesNotSend(cronTicker, stored, jsonString, dashboardOptions.DashboardJsonOptions);
        }

        var result = await cronTickerManager.UpdateAsync(cronTicker, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Cron ticker updated successfully" : FailureMessage(context, "Failed to update cron ticker", result.Exception)
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task ToggleCronTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());
        bool.TryParse(context.Request.Query["isEnabled"].ToString(), out var isEnabled);

        id = await VisibleCron<TTimeTicker, TCronTicker>(context, id, cancellationToken);
        var success = await repository.ToggleCronTickerAsync(id, isEnabled, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = success,
            Message = success ? $"Cron ticker {(isEnabled ? "enabled" : "disabled")} successfully" : "Failed to toggle cron ticker"
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task RunCronTickerOnDemand<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var persistenceProvider = context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        id = await VisibleCron<TTimeTicker, TCronTicker>(context, id, cancellationToken);

        // A cron ticker that is gone, for example deleted from another browser tab, has nothing to run. Without this
        // check an occurrence pointing at nothing would be stored first.
        if (await persistenceProvider.GetCronTickerById(id, cancellationToken) is null)
        {
            context.Response.StatusCode = 404;
            return;
        }

        await repository.AddOnDemandCronTickerOccurrenceAsync(id, cancellationToken);
        context.Response.StatusCode = 200;
    }

    private static async Task DeleteCronTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var cronTickerManager = context.RequestServices.GetRequiredService<ICronTickerManager<TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        id = await VisibleCron<TTimeTicker, TCronTicker>(context, id, cancellationToken);
        var result = await cronTickerManager.DeleteAsync(id, cancellationToken);

        await WriteJson(context, new ActionResponse
        {
            Success = result.IsSucceeded,
            Message = result.IsSucceeded ? "Cron ticker deleted successfully" : "Failed to delete cron ticker"
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task DeleteCronTickerOccurrence<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var cancellationToken = context.RequestAborted;
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        id = await VisibilityScope<TTimeTicker, TCronTicker>.For(context).VisibleOccurrenceIdAsync(context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(), id, cancellationToken);
        await repository.DeleteCronTickerOccurrenceByIdAsync(id, cancellationToken);
        context.Response.StatusCode = 200;
    }

    private static async Task CancelTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var id = Guid.Parse(context.Request.Query["id"].ToString());

        // A ticker the user may not see is not running, as far as this user can tell.
        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        var provider = context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
        var visible = scope.Filter == null
            || await scope.CanSeeTimeTickerAsync(provider, id, context.RequestAborted)
            || await scope.CanSeeOccurrenceAsync(provider, id, context.RequestAborted);

        if (visible && repository.CancelTickerById(id))
        {
            context.Response.StatusCode = 200;
            return;
        }

        // Only this node's running jobs can be cancelled here. The status code stays 400 as before; the body says why.
        context.Response.StatusCode = 400;
        await WriteJson(context, new CancelRefusedResponse
        {
            Reason = "not-running-on-this-node",
            Message = "No job for this ticker is running on the node that answered. It may be running on another node, "
                + "or the node that started it is gone.",
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTickerRequest<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;
        var tickerId = Guid.Parse(context.Request.RouteValues["id"]?.ToString()!);
        Enum.TryParse<TickerType>(context.Request.Query["tickerType"].ToString(), out var tickerType);

        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        var provider = context.RequestServices.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
        tickerId = tickerType == TickerType.TimeTicker
            ? await scope.VisibleTimeTickerIdAsync(provider, tickerId, cancellationToken)
            : await scope.VisibleCronTickerIdAsync(provider, tickerId, cancellationToken);

        var resultData = await repository.GetTickerRequestByIdAsync(tickerId, tickerType, cancellationToken);

        var response = new TickerRequestResponse
        {
            Result = resultData.Item1,
            MatchType = resultData.Item2,
        };
        await WriteJson(context, response, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetTickerFunctions<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        var scope = VisibilityScope<TTimeTicker, TCronTicker>.For(context);
        var result = repository.GetTickerFunctions().Where(x => scope.CanSeeFunction(x.Item1)).Select(x => new TickerFunctionResponse
        {
            FunctionName = x.Item1,
            FunctionRequestNamespace = x.Item2.Item1,
            FunctionRequestType = x.Item2.Item2,
            Priority = (int)x.Item2.Item3,
        }).ToArray();

        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetNextTicker<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var executionContext = context.RequestServices.GetRequiredService<TickerExecutionContext>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        var result = new NextTickerResponse
        {
            NextOccurrence = executionContext.GetNextPlannedOccurrence()
        };
        await WriteJson(context, result, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task StopTickerHost<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var scheduler = context.RequestServices.GetRequiredService<ISharpTickerHostScheduler>();

        await scheduler.StopAsync();
        context.Response.StatusCode = 200;
    }

    private static async Task StartTickerHost<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var scheduler = context.RequestServices.GetRequiredService<ISharpTickerHostScheduler>();

        await scheduler.StartAsync();
        context.Response.StatusCode = 200;
    }

    private static Task RestartTickerHost<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var scheduler = context.RequestServices.GetRequiredService<ISharpTickerHostScheduler>();

        scheduler.Restart();
        context.Response.StatusCode = 200;
        return Task.CompletedTask;
    }

    private static async Task GetTickerHostStatus<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var scheduler = context.RequestServices.GetRequiredService<ISharpTickerHostScheduler>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();

        var taskScheduler = context.RequestServices.GetService<ISharpTickerTaskScheduler>();

        await WriteJson(context, new HostStatusResponse
        {
            IsRunning = scheduler.IsRunning,
            ActiveThreads = taskScheduler?.ActiveWorkers ?? 0
        }, dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetLastWeekJobStatus<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var jobStatuses = await repository.GetLastWeekJobStatusesAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, jobStatuses.Select(x => new TupleResponse<int, int> { Item1 = x.Item1, Item2 = x.Item2 }).ToArray(), dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetJobStatuses<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var jobStatuses = await repository.GetOverallJobStatusesAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        await WriteJson(context, jobStatuses.Select(x => new TupleResponse<TickerStatus, int> { Item1 = x.Item1, Item2 = x.Item2 }).ToArray(), dashboardOptions.DashboardJsonOptions);
    }

    private static async Task GetMachineJobs<TTimeTicker, TCronTicker>(HttpContext context)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var repository = context.RequestServices.GetRequiredService<ITickerDashboardRepository<TTimeTicker, TCronTicker>>();
        var dashboardOptions = context.RequestServices.GetRequiredService<DashboardOptionsBuilder>();
        var cancellationToken = context.RequestAborted;

        var machineJobs = await repository.GetMachineJobsAsync(cancellationToken, visibility: VisibilityScope<TTimeTicker, TCronTicker>.For(context).Filter);
        var response = machineJobs
            .Select(x => new LockHolderResponse { Item1 = x.Node, Item2 = x.Jobs, LastLockedAt = x.LastLockedAt })
            .ToArray();

        // A job keeps the name of the node that locked it, so the names alone do not tell which nodes run. Only the Redis
        // heartbeat does; without Redis HasHeartbeat stays null.
        var heartbeats = context.RequestServices.GetService<ISharpTickerRedisContext>();
        if (heartbeats?.HasRedisConnection == true)
        {
            try
            {
                // Started together: one after another, a few hundred names add up to seconds per load.
                var holders = response.Where(x => x.Item1 != Infrastructure.Dashboard.TickerDashboardRepository<TTimeTicker, TCronTicker>.UnknownMachine).ToArray();
                var found = await Task.WhenAll(holders.Select(x => heartbeats.HasHeartbeatAsync(x.Item1, cancellationToken)));
                for (var i = 0; i < holders.Length; i++)
                    holders[i].HasHeartbeat = found[i];
            }
            catch (Exception ex)
            {
                foreach (var holder in response)
                    holder.HasHeartbeat = null;
                context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(DashboardEndpoints))
                    .LogDebug(ex, "The heartbeats of the nodes could not be read for the Lock holders panel.");
            }
        }

        await WriteJson(context, response, dashboardOptions.DashboardJsonOptions);
    }

    internal static string? ToIanaTimeZoneId(TimeZoneInfo? timeZone)
    {
        if (timeZone == null)
            return null;

        var id = timeZone.Id;

        // Already an IANA id (contains '/')
        if (id.Contains('/') || id == "UTC")
            return id;

        // Convert Windows timezone id to IANA
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var ianaId))
            return ianaId;

        // Fallback: return the original id
        return id;
    }

    #endregion
}
