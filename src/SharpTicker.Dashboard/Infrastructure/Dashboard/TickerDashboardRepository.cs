using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SharpTicker.Utilities;
using SharpTicker.Utilities.DashboardDtos;
using SharpTicker.Utilities.Entities;
using SharpTicker.Utilities.Enums;
using SharpTicker.Utilities.Infrastructure;
using SharpTicker.Utilities.Interfaces;
using SharpTicker.Utilities.Models;

namespace SharpTicker.Dashboard.Infrastructure.Dashboard
{
    internal class TickerDashboardRepository<TTimeTicker, TCronTicker> : ITickerDashboardRepository<TTimeTicker, TCronTicker> 
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        /// <summary>Name shown for jobs that are locked but have no lock holder recorded.</summary>
        internal const string UnknownMachine = "unknown";

        private readonly ITickerPersistenceProvider<TTimeTicker, TCronTicker> _persistenceProvider;
        private readonly ISharpTickerHostScheduler _sharpTickerHostScheduler;
        private readonly ISharpTickerDispatcher _dispatcher;
        private readonly ISharpTickerNotificationHubSender _notificationHubSender;
        private readonly TickerExecutionContext _executionContext;
        private readonly DashboardOptionsBuilder _dashboardOptions;
        private readonly ClaimPutBackRetryList _putBackRetry;
        public TickerDashboardRepository(
            TickerExecutionContext executionContext,
            ITickerPersistenceProvider<TTimeTicker, TCronTicker> persistenceProvider,
            ISharpTickerHostScheduler sharpTickerHostScheduler, 
            ISharpTickerNotificationHubSender notificationHubSender, 
            DashboardOptionsBuilder dashboardOptions,
            ISharpTickerDispatcher dispatcher)
            : this(executionContext, persistenceProvider, sharpTickerHostScheduler, notificationHubSender, dashboardOptions, dispatcher, null)
        {
        }

        // putBackRetry: registered only when the background services run; see InternalTickerManager.
        public TickerDashboardRepository(
            TickerExecutionContext executionContext,
            ITickerPersistenceProvider<TTimeTicker, TCronTicker> persistenceProvider,
            ISharpTickerHostScheduler sharpTickerHostScheduler,
            ISharpTickerNotificationHubSender notificationHubSender,
            DashboardOptionsBuilder dashboardOptions,
            ISharpTickerDispatcher dispatcher,
            ClaimPutBackRetryList putBackRetry)
        {
            _putBackRetry = putBackRetry;
            _persistenceProvider = persistenceProvider ?? throw new ArgumentNullException(nameof(persistenceProvider));
            _sharpTickerHostScheduler = sharpTickerHostScheduler ?? throw new ArgumentNullException(nameof(sharpTickerHostScheduler));
            _notificationHubSender = notificationHubSender ?? throw new ArgumentNullException(nameof(notificationHubSender));
            _executionContext = executionContext ??  throw new ArgumentNullException(nameof(executionContext));
            _dashboardOptions = dashboardOptions ?? throw new ArgumentNullException(nameof(dashboardOptions));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public async Task<TTimeTicker[]> GetTimeTickersAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
            => await _persistenceProvider.GetTimeTickers(visibility?.TimeTickers, cancellationToken);
        
        public async Task<PaginationResult<TTimeTicker>> GetTimeTickersPaginatedAsync(int pageNumber, int pageSize, TickerStatus? status = null, string search = null, CancellationToken cancellationToken = default, TickerVisibility<TTimeTicker, TCronTicker> visibility = null, DateTime? from = null, DateTime? to = null)
        {
            var start = from ?? default;
            var end = to ?? default;
            var predicate = BuildTimeTickerFilter(status, search)
                .And(BuildTimeRange<TTimeTicker>(from, to, x => x.ExecutionTime >= start, x => x.ExecutionTime < end))
                .And(visibility?.TimeTickers);
            return await _persistenceProvider.GetTimeTickersPaginated(predicate, pageNumber, pageSize, cancellationToken);
        }

        /// <summary>
        /// The planned-time window of a dashboard list: from is included, to is not; a missing end leaves that side open.
        /// The two conditions are passed in because each entity names its planned time on its own type.
        /// </summary>
        internal static Expression<Func<T, bool>> BuildTimeRange<T>(DateTime? from, DateTime? to,
            Expression<Func<T, bool>> fromCondition, Expression<Func<T, bool>> toCondition)
            => (from.HasValue ? fromCondition : null).And(to.HasValue ? toCondition : null);

        internal static Expression<Func<TTimeTicker, bool>> BuildTimeTickerFilter(TickerStatus? status, string search)
        {
            var term = string.IsNullOrWhiteSpace(search) ? null : search;

            if (status is { } s && term is not null)
                return x => x.Status == s &&
                    ((x.Function != null && x.Function.Contains(term)) ||
                     (x.ExceptionMessage != null && x.ExceptionMessage.Contains(term)));

            if (status is { } statusOnly)
                return x => x.Status == statusOnly;

            if (term is not null)
                return x => (x.Function != null && x.Function.Contains(term)) ||
                            (x.ExceptionMessage != null && x.ExceptionMessage.Contains(term));

            return null;
        }

        public async Task<IList<Tuple<TickerStatus, int>>> GetTimeTickerFullDataAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var statusCounts = await CountByStatusAsync(VisibleTimeTickers(visibility), cancellationToken);

            // Every status is included, also the ones with a count of 0
            return Enum.GetValues<TickerStatus>()
                .Select(status => new Tuple<TickerStatus, int>(status, statusCounts.GetValueOrDefault(status, 0)))
                .ToList();
        }

        /// <summary>
        /// The time tickers the status counts and the jobs per machine are made of: the top-level ones the user may see, the
        /// rows GetTimeTickers returns. Their children are not loaded.
        /// </summary>
        private ITickerQueryable<TTimeTicker> VisibleTimeTickers(TickerVisibility<TTimeTicker, TCronTicker> visibility)
        {
            var query = _persistenceProvider.TimeTickersQuery().AsNoTracking().Where(x => x.ParentId == null);
            return visibility?.TimeTickers == null ? query : query.Where(visibility.TimeTickers);
        }

        /// <summary>The occurrences of the crons the user may see, without their cron.</summary>
        private async Task<ITickerQueryable<CronTickerOccurrenceEntity<TCronTicker>>> VisibleOccurrencesAsync(
            TickerVisibility<TTimeTicker, TCronTicker> visibility, CancellationToken cancellationToken)
        {
            var query = _persistenceProvider.CronTickerOccurrencesQuery().AsNoTracking();
            var ofVisibleCrons = await OccurrencesOfVisibleCronsAsync(visibility, cancellationToken);
            return ofVisibleCrons == null ? query : query.Where(ofVisibleCrons);
        }

        private Task<Dictionary<TickerStatus, int>> CountByStatusAsync(ITickerQueryable<TTimeTicker> rows, CancellationToken cancellationToken)
            => CountByStatusAsync(rows, status => x => x.Status == status, x => x.Status, cancellationToken);

        private Task<Dictionary<TickerStatus, int>> CountByStatusAsync(ITickerQueryable<CronTickerOccurrenceEntity<TCronTicker>> rows, CancellationToken cancellationToken)
            => CountByStatusAsync(rows, status => x => x.Status == status, x => x.Status, cancellationToken);

        /// <summary>
        /// The number of rows per status, for the statuses that occur. A store with a query of its own (EF Core, MongoDB, a
        /// custom provider) counts each status, so no row is read. The in-memory query of the in-memory and Redis stores
        /// reads every row for each count, so there the rows are read once and counted here, as up to 1.5.2.
        /// </summary>
        private static async Task<Dictionary<TickerStatus, int>> CountByStatusAsync<TEntity>(
            ITickerQueryable<TEntity> rows,
            Func<TickerStatus, Expression<Func<TEntity, bool>>> hasStatus,
            Func<TEntity, TickerStatus> statusOf,
            CancellationToken cancellationToken)
        {
            if (rows is InMemoryTickerQueryable<TEntity>)
            {
                return (await rows.ToArrayAsync(cancellationToken).ConfigureAwait(false))
                    .GroupBy(statusOf)
                    .ToDictionary(g => g.Key, g => g.Count());
            }

            var counts = new Dictionary<TickerStatus, int>();
            foreach (var status in Enum.GetValues<TickerStatus>())
            {
                var count = await rows.Where(hasStatus(status)).CountAsync(cancellationToken).ConfigureAwait(false);
                if (count > 0)
                    counts[status] = count;
            }

            return counts;
        }

        public async Task<IList<TickerGraphData>> GetTimeTickersGraphSpecificDataAsync(
            int pastDays,
            int futureDays,
            CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var today = DateTime.UtcNow.Date;
            var startDate = today.AddDays(pastDays);
            var endDate = today.AddDays(futureDays);

            Expression<Func<TTimeTicker, bool>> inRange = x =>
                (x.ExecutionTime != null) &&
                (x.ExecutionTime.Value.Date >= startDate && x.ExecutionTime.Value.Date <= endDate);
            var timeTickers = await _persistenceProvider.GetTimeTickers(inRange.And(visibility?.TimeTickers), cancellationToken);

            // Get all possible statuses once
            var allStatuses = Enum.GetValues<TickerStatus>();

            var rawData = timeTickers
                .GroupBy(x => new { x.ExecutionTime!.Value.Date, x.Status })
                .Select(g => new
                {
                    g.Key.Date,
                    g.Key.Status,
                    Count = g.Count()
                })
                .ToList();

            // Build the final result: one entry per date, with all statuses filled
            var allDates = Enumerable.Range(0, (endDate - startDate).Days + 1)
                .Select(offset => startDate.AddDays(offset))
                .ToList();

            var groupedData = rawData
                .GroupBy(x => x.Date)
                .ToDictionary(g => g.Key, g => g.ToDictionary(s => s.Status, s => s.Count));

            var finalData = allDates.Select(date =>
            {
                var statusCounts = groupedData.TryGetValue(date, out var statusData)
                    ? statusData
                    : new Dictionary<TickerStatus, int>();

                var results = allStatuses
                    .Select(status => new Tuple<int, int>(
                        (int)status,
                        statusCounts.GetValueOrDefault(status, 0)))
                    .ToArray();

                return new TickerGraphData
                {
                    Date = date,
                    Results = results
                };
            }).ToList();
            return finalData;
        }

        public async Task<IList<TickerGraphData>> GetCronTickersGraphSpecificDataByIdAsync(Guid id, int pastDays,
            int futureDays,
            CancellationToken cancellationToken)
        {
            var today = DateTime.UtcNow.Date;
            var startDate = today.AddDays(pastDays);
            var endDate = today.AddDays(futureDays);

            var cronTickerOccurrences =
                await _persistenceProvider.GetAllCronTickerOccurrences((x => x.CronTickerId == id && x.ExecutionTime.Date >= startDate && x.ExecutionTime.Date <= endDate), cancellationToken);

            var allStatuses = Enum.GetValues<TickerStatus>();

            var rawData = cronTickerOccurrences
                .GroupBy(x => new { x.ExecutionTime.Date, x.Status })
                .Select(g => new
                {
                    g.Key.Date,
                    g.Key.Status,
                    Count = g.Count()
                })
                .ToList();

            var allDates = Enumerable.Range(0, (endDate - startDate).Days + 1)
                .Select(offset => startDate.AddDays(offset))
                .ToList();

            var groupedData = rawData
                .GroupBy(x => x.Date)
                .ToDictionary(g => g.Key, g => g.ToDictionary(s => s.Status, s => s.Count));

            var finalData = allDates.Select(date =>
            {
                var statusCounts = groupedData.TryGetValue(date, out var statusData)
                    ? statusData
                    : new Dictionary<TickerStatus, int>();

                var results = allStatuses
                    .Select(status => new Tuple<int, int>(
                        (int)status,
                        statusCounts.GetValueOrDefault(status, 0)))
                    .ToArray();

                return new TickerGraphData
                {
                    Date = date,
                    Results = results
                };
            }).ToList();

            return finalData;
        }

        public async Task<IList<Tuple<TickerStatus, int>>> GetCronTickerFullDataAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var statusCounts = await CountByStatusAsync(await VisibleOccurrencesAsync(visibility, cancellationToken), cancellationToken);

            // Every status is included, also the ones with a count of 0
            return Enum.GetValues<TickerStatus>()
                .Select(status => new Tuple<TickerStatus, int>(status, statusCounts.GetValueOrDefault(status, 0)))
                .ToList();
        }

        public async Task<IList<TickerGraphData>> GetCronTickersGraphSpecificDataAsync(
            int pastDays,
            int futureDays,
            CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var today = DateTime.UtcNow.Date;
            var startDate = today.AddDays(pastDays);
            var endDate = today.AddDays(futureDays);

            Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>> inRange = x => x.ExecutionTime.Date >= startDate && x.ExecutionTime.Date <= endDate;
            var cronTickerOccurrences = await _persistenceProvider
                .GetAllCronTickerOccurrences(inRange.And(await OccurrencesOfVisibleCronsAsync(visibility, cancellationToken)), cancellationToken: cancellationToken);
            
            var allStatuses = Enum.GetValues<TickerStatus>();

            var rawData = cronTickerOccurrences
                .GroupBy(x => new { x.ExecutionTime.Date, x.Status })
                .Select(g => new
                {
                    g.Key.Date,
                    g.Key.Status,
                    Count = g.Count()
                })
                .ToList();

            var allDates = Enumerable.Range(0, (endDate - startDate).Days + 1)
                .Select(offset => startDate.AddDays(offset))
                .ToList();

            var groupedData = rawData
                .GroupBy(x => x.Date)
                .ToDictionary(g => g.Key, g => g.ToDictionary(s => s.Status, s => s.Count));

            var finalData = allDates.Select(date =>
            {
                var statusCounts = groupedData.TryGetValue(date, out var statusData)
                    ? statusData
                    : new Dictionary<TickerStatus, int>();

                var results = allStatuses
                    .Select(status => new Tuple<int, int>(
                        (int)status,
                        statusCounts.GetValueOrDefault(status, 0)))
                    .ToArray();

                return new TickerGraphData
                {
                    Date = date,
                    Results = results
                };
            }).ToList();

            return finalData;
        }

        public async Task<IList<(int, int)>> GetLastWeekJobStatusesAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var endDate = DateTime.UtcNow.Date;
            var startDate = endDate.AddDays(-7);

            Expression<Func<TTimeTicker, bool>> timeInRange = x =>
                (x.ExecutionTime != null) &&
                (x.ExecutionTime.Value.Date >= startDate && x.ExecutionTime.Value.Date <= endDate);
            var timeTickers = await _persistenceProvider.GetTimeTickers(timeInRange.And(visibility?.TimeTickers), cancellationToken);
            
            var timeTickerStatuses = timeTickers
                .Select(x => x.Status)
                .ToList();

            Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>> occurrenceInRange = x => x.ExecutionTime.Date >= startDate && x.ExecutionTime.Date <= endDate;
            var cronTickerOccurrences = await _persistenceProvider
                .GetAllCronTickerOccurrences(occurrenceInRange.And(await OccurrencesOfVisibleCronsAsync(visibility, cancellationToken)), cancellationToken);
            
            var cronTickerStatuses = cronTickerOccurrences
                .Select(x => x.Status)
                .ToList();

            // Merge all statuses into one list
            var allStatuses = timeTickerStatuses.Concat(cronTickerStatuses).ToList();

            // Count per type
            var doneOrDueDoneCount = allStatuses.Count(x => x is TickerStatus.Done or TickerStatus.DueDone);
            var failedCount = allStatuses.Count(x => x == TickerStatus.Failed);
            var cancelledCount = allStatuses.Count(x => x == TickerStatus.Cancelled);
            var totalCount = allStatuses.Count;

            // Entry 3 was added so the dashboard can name the final jobs of the same week; entries 0 to 2 keep their meaning
            return new List<(int, int)>
            {
                (0, doneOrDueDoneCount),
                (1, failedCount),
                (2, totalCount),
                (3, cancelledCount)
            };
        }

        public async Task<IList<(TickerStatus, int)>> GetOverallJobStatusesAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            var timeStatusCounts = await CountByStatusAsync(VisibleTimeTickers(visibility), cancellationToken);
            var cronStatusCounts = await CountByStatusAsync(await VisibleOccurrencesAsync(visibility, cancellationToken), cancellationToken);

            // Only the statuses that occur, in either table
            return Enum.GetValues<TickerStatus>()
                .Select(status => (status, timeStatusCounts.GetValueOrDefault(status, 0) + cronStatusCounts.GetValueOrDefault(status, 0)))
                .Where(x => x.Item2 > 0)
                .ToList();
        }

        /// <summary>
        /// The node identifiers that locked the jobs still in the store, each with its number of jobs and its latest lock,
        /// latest first. A job keeps the identifier after it ended, so this is not the list of nodes that run now (#31).
        /// </summary>
        public async Task<IList<(string Node, int Jobs, DateTime LastLockedAt)>> GetMachineJobsAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
        {
            // The locked rows are read, because the query of a store cannot group by the lock holder; their children and
            // cron are not.
            var timeTickers = await VisibleTimeTickers(visibility).Where(x => x.LockedAt != null).ToArrayAsync(cancellationToken);

            var cronTickerOccurrences = await (await VisibleOccurrencesAsync(visibility, cancellationToken))
                .Where(x => x.LockedAt != null)
                .ToArrayAsync(cancellationToken);

            var locks = timeTickers.Select(x => (Holder: x.LockHolder, LockedAt: x.LockedAt.Value))
                .Concat(cronTickerOccurrences.Select(x => (Holder: x.LockHolder, LockedAt: x.LockedAt.Value)));

            return locks
                .GroupBy(x => x.Holder ?? UnknownMachine, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Node: g.Key, Jobs: g.Count(), LastLockedAt: AsUtc(g.Max(x => x.LockedAt))))
                .OrderByDescending(x => x.LastLockedAt)
                .ThenByDescending(x => x.Jobs)
                .ToList();
        }

        // Lock times are written in UTC; a store may read them back without the kind (SQLite).
        private static DateTime AsUtc(DateTime value)
            => value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

        public async Task<CronTickerEntity[]> GetCronTickersAsync(CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null)
            => await _persistenceProvider.GetCronTickers(visibility?.CronTickers, cancellationToken);

        /// <summary>
        /// The condition that keeps the occurrences of the crons the user may see, or null when nothing is restricted.
        /// The visible cron ids are read first and the occurrences are matched on them, which every store can run, and
        /// which does not depend on an occurrence having its cron loaded.
        /// </summary>
        private async Task<Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>>> OccurrencesOfVisibleCronsAsync(
            TickerVisibility<TTimeTicker, TCronTicker> visibility, CancellationToken cancellationToken)
        {
            if (visibility?.CronTickers == null)
                return null;

            var visibleIds = (await _persistenceProvider.GetCronTickers(visibility.CronTickers, cancellationToken))
                .Select(x => x.Id)
                .ToList(); // a List, so the store sees Enumerable.Contains

            return x => visibleIds.Contains(x.CronTickerId);
        }
        
        public async Task<PaginationResult<CronTickerEntity>> GetCronTickersPaginatedAsync(int pageNumber, int pageSize, CancellationToken cancellationToken, TickerVisibility<TTimeTicker, TCronTicker> visibility = null, bool? isEnabled = null)
        {
            // Only the crons with this enabled state, when the caller asks for one
            Expression<Func<TCronTicker, bool>> enabledState = isEnabled == true ? x => x.IsEnabled : isEnabled == false ? x => !x.IsEnabled : null;

            // We need to cast TCronTicker[] to CronTickerEntity[] for the pagination result
            var result = await _persistenceProvider.GetCronTickersPaginated(enabledState.And(visibility?.CronTickers), pageNumber, pageSize, cancellationToken);
            return new PaginationResult<CronTickerEntity>(
                result.Items.Cast<CronTickerEntity>(),
                result.TotalCount,
                result.PageNumber,
                result.PageSize
            );
        }
        
        public async Task AddOnDemandCronTickerOccurrenceAsync(Guid id, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var onDemandOccurrence = new CronTickerOccurrenceEntity<TCronTicker>
            {
                Id = Guid.NewGuid(),
                Status = TickerStatus.Idle,
                ExecutionTime = now,
                LockedAt = null,
                CronTickerId = id
            };

            await _persistenceProvider.InsertCronTickerOccurrences([onDemandOccurrence], cancellationToken);

            // Acquire and run immediately. When the claim fails, the store has put back what it claimed; a row it could not
            // put back goes to the retry list, so the scheduler loop puts it back later. The request still fails.
            CronTickerOccurrenceEntity<TCronTicker>[] acquired;
            try
            {
                acquired = await _persistenceProvider
                    .AcquireImmediateCronOccurrencesAsync([onDemandOccurrence.Id], cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _putBackRetry?.AddFrom(ex);
                throw;
            }

            CronTickerOccurrenceEntity<TCronTicker>? acquiredOccurrence = null;

            if (acquired.Length > 0)
            {
                var occurrence = acquired[0];

                // The row is InProgress for this node now, so nothing below may throw before the dispatch, which runs the
                // job or puts the claim back. A provider that does not fill CronTicker still has the cron stored.
                var cron = occurrence.CronTicker
                    ?? await _persistenceProvider.GetCronTickerById(occurrence.CronTickerId, CancellationToken.None).ConfigureAwait(false);
                if (cron is null)
                {
                    // The cron was deleted after the endpoint checked it. The occurrence this call stored points at nothing,
                    // and a fallback that took it back would have no function to run, so it is removed instead.
                    await _persistenceProvider.RemoveCronTickerOccurrences([occurrence.Id], CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                acquiredOccurrence = occurrence;
                var context = new InternalFunctionContext
                {
                    ParentId = occurrence.CronTickerId,
                    FunctionName = cron.Function,
                    TickerId = occurrence.Id,
                    Type = TickerType.CronTickerOccurrence,
                    Retries = cron.Retries,
                    RetryIntervals = cron.RetryIntervals,
                    ExecutionTime = occurrence.ExecutionTime,
                    ClaimMarker = occurrence.UpdatedAt
                };

                // Populate cached delegate and priority so the dispatcher can execute the job
                if (TickerFunctionProvider.TickerFunctions.TryGetValue(context.FunctionName, out var tickerItem))
                {
                    context.CachedDelegate = tickerItem.Delegate;
                    context.CachedPriority = tickerItem.Priority;
                    context.CachedMaxConcurrency = tickerItem.MaxConcurrency;
                }

                await _dispatcher.DispatchAsync([context], cancellationToken).ConfigureAwait(false);
            }

            // Notify dashboard about the new occurrence (prefer the acquired version if available)
            if (_notificationHubSender != null)
                await _notificationHubSender.AddCronOccurrenceAsync(id, acquiredOccurrence ?? onDemandOccurrence);
        }

        public async Task<CronTickerOccurrenceEntity<TCronTicker>[]> GetCronTickersOccurrencesAsync(Guid cronTickerId, CancellationToken cancellationToken)
        {
            return await _persistenceProvider.GetAllCronTickerOccurrences(x => x.CronTickerId == cronTickerId, cancellationToken);
        }
        
        public async Task<PaginationResult<CronTickerOccurrenceEntity<TCronTicker>>> GetCronTickersOccurrencesPaginatedAsync(Guid cronTickerId, int pageNumber, int pageSize, TickerStatus? status = null, CancellationToken cancellationToken = default, DateTime? from = null, DateTime? to = null)
        {
            // Without a status or a window every run of the cron is listed, as before.
            Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>> predicate = status is { } s
                ? x => x.CronTickerId == cronTickerId && x.Status == s
                : x => x.CronTickerId == cronTickerId;
            var start = from ?? default;
            var end = to ?? default;
            predicate = predicate.And(BuildTimeRange<CronTickerOccurrenceEntity<TCronTicker>>(from, to,
                x => x.ExecutionTime >= start, x => x.ExecutionTime < end));
            return await _persistenceProvider.GetAllCronTickerOccurrencesPaginated(predicate, pageNumber, pageSize, cancellationToken);
        }

        public async Task<IList<CronOccurrenceTickerGraphData>> GetCronTickersOccurrencesGraphDataAsync(Guid guid, CancellationToken cancellationToken)
        {
            var maxTotalDays = 14;
            var today = DateTime.UtcNow.Date;

            var cronTickerOccurrencesPast =
                await _persistenceProvider.GetAllCronTickerOccurrences(x => x .CronTickerId == guid && x.ExecutionTime.Date < today,cancellationToken);
            var pastData = cronTickerOccurrencesPast
                .GroupBy(x => x.ExecutionTime.Date)
                .Select(group => new CronOccurrenceTickerGraphData
                {
                    Date = group.Key,
                    Results = group
                        .GroupBy(x => x.Status)
                        .Select(statusGroup => new Tuple<int, int>((int)statusGroup.Key, statusGroup.Count()))
                        .ToArray()
                })
                .OrderBy(d => d.Date)
                .ToList();

            var cronTickerOccurrencesToday =
                await _persistenceProvider.GetAllCronTickerOccurrences(x => x .CronTickerId == guid && x.ExecutionTime.Date == today, cancellationToken);
            
            var todayData = cronTickerOccurrencesToday
                .GroupBy(x => x.ExecutionTime.Date)
                .Select(group => new CronOccurrenceTickerGraphData
                {
                    Date = group.Key,
                    Results = group
                        .GroupBy(x => x.Status)
                        .Select(statusGroup => new Tuple<int, int>((int)statusGroup.Key, statusGroup.Count()))
                        .ToArray()
                })
                .FirstOrDefault() ?? new CronOccurrenceTickerGraphData
                {
                    Date = today,
                    Results = []
                };

            var cronTickerOccurrencesFuture =
                await _persistenceProvider.GetAllCronTickerOccurrences(x => x .CronTickerId == guid && x.ExecutionTime.Date > today,cancellationToken);
            var futureData = cronTickerOccurrencesFuture
                .GroupBy(x => x.ExecutionTime.Date)
                .Select(group => new CronOccurrenceTickerGraphData
                {
                    Date = group.Key,
                    Results = group
                        .GroupBy(x => x.Status)
                        .Select(statusGroup => new Tuple<int, int>((int)statusGroup.Key, statusGroup.Count()))
                        .ToArray()
                })
                .OrderBy(d => d.Date)
                .ToList();

            int pastDaysWithData = pastData.Count;
            int futureDaysWithData = futureData.Count;

            int remainingSlots = maxTotalDays - 1; // Exclude today
            int emptyPastSlots = Math.Max(0, (remainingSlots - futureDaysWithData) / 2);
            int emptyFutureSlots = Math.Max(0, remainingSlots - pastDaysWithData - emptyPastSlots);

            List<CronOccurrenceTickerGraphData> emptyPastDays = new List<CronOccurrenceTickerGraphData>();
            if (emptyPastSlots > 0)
            {
                var firstPastDate = pastData.FirstOrDefault()?.Date ?? today.AddDays(-1);
                for (int i = 1; i <= emptyPastSlots; i++)
                {
                    emptyPastDays.Add(new CronOccurrenceTickerGraphData
                    {
                        Date = firstPastDate.AddDays(-i),
                        Results = []
                    });
                }
            }

            List<CronOccurrenceTickerGraphData> emptyFutureDays = new List<CronOccurrenceTickerGraphData>();
            if (emptyFutureSlots > 0)
            {
                var lastFutureDate = futureData.LastOrDefault()?.Date ?? today.AddDays(1);
                for (int i = 1; i <= emptyFutureSlots; i++)
                {
                    emptyFutureDays.Add(new CronOccurrenceTickerGraphData
                    {
                        Date = lastFutureDate.AddDays(i),
                        Results = []
                    });
                }
            }

            var completeData = emptyPastDays
                .Concat(pastData)
                .Append(todayData)
                .Concat(futureData)
                .Concat(emptyFutureDays)
                .OrderBy(d => d.Date)
                .Take(maxTotalDays)
                .ToList();

            var startDate = completeData.First().Date;
            var endDate = completeData.Last().Date;
            var allDates = Enumerable.Range(0, (endDate - startDate).Days + 1)
                .Select(offset => startDate.AddDays(offset))
                .ToList();

            var finalData = allDates
                .Select(date => completeData.FirstOrDefault(d => d.Date == date) ?? new CronOccurrenceTickerGraphData
                {
                    Date = date,
                    Results = []
                })
                .ToList();

            return finalData;
        }

        public async Task<bool> ToggleCronTickerAsync(Guid id, bool isEnabled, CancellationToken cancellationToken)
        {
            var cronTicker = await _persistenceProvider.GetCronTickerById(id, cancellationToken);
            if (cronTicker == null)
                return false;

            cronTicker.IsEnabled = isEnabled;
            cronTicker.UpdatedAt = DateTime.UtcNow;

            var affectedRows = await _persistenceProvider.UpdateCronTickers([cronTicker], cancellationToken);

            if (affectedRows > 0)
            {
                _sharpTickerHostScheduler.Restart();
                await _notificationHubSender.UpdateCronTickerNotifyAsync(cronTicker);
            }

            return affectedRows > 0;
        }

        public bool CancelTickerById(Guid tickerId)
            => TickerCancellationTokenManager.RequestTickerCancellationById(tickerId);

        public async Task DeleteCronTickerOccurrenceByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            await _persistenceProvider.RemoveCronTickerOccurrences([id], cancellationToken);
            
            if(_executionContext.Functions.Any(x => x.TickerId == id))
                _sharpTickerHostScheduler.Restart();
        }

        public async Task<(string, int)> GetTickerRequestByIdAsync(Guid tickerId, TickerType tickerType, CancellationToken cancellationToken)
        {
            byte[] jsonRequestBytes;
            string functionName;

            if (tickerType == TickerType.TimeTicker)
            {
                var timeTicker = await _persistenceProvider.GetTimeTickerById(tickerId, cancellationToken);

                if (timeTicker == null)
                    return (string.Empty, 0);

                jsonRequestBytes = timeTicker.Request;
                functionName = timeTicker.Function;
            }
            else
            {
                var cronTicker = await _persistenceProvider.GetCronTickerById(tickerId, cancellationToken);

                if (cronTicker == null)
                    return (string.Empty, 0);

                jsonRequestBytes = cronTicker.Request;
                functionName = cronTicker.Function;
            }

            if (jsonRequestBytes == null)
                return (string.Empty, 0);

            var jsonRequest = TickerHelper.ReadTickerRequestAsString(jsonRequestBytes);

            if (!TickerFunctionProvider.TickerFunctionRequestTypes.TryGetValue(functionName,
                    out var functionTypeContext)) return (jsonRequest, 2);
            try
            {
                var typeInfo = _dashboardOptions.DashboardJsonOptions.GetTypeInfo(functionTypeContext.Item2);
                JsonSerializer.Deserialize(jsonRequest, typeInfo);
                return (jsonRequest, 1);
            }
            catch
            {
                return (jsonRequest, 2);
            }
        }

        public IEnumerable<(string, (string, string, TickerTaskPriority))> GetTickerFunctions()
        {
            foreach (var tickerFunction in TickerFunctionProvider.TickerFunctions.Select(x => new { x.Key, x.Value.Priority }))
            {
                if (TickerFunctionProvider.TickerFunctionRequestTypes.TryGetValue(tickerFunction.Key,
                        out var functionTypeContext) &&
                    functionTypeContext.Item2 != null)
                {
                    JsonExampleGenerator.TryGenerateExampleJson(functionTypeContext.Item2, out var exampleJson);
                    yield return (tickerFunction.Key, (functionTypeContext.Item1, exampleJson, tickerFunction.Priority));
                }
                else if (TickerFunctionProvider.TickerFunctionRequestInfos.TryGetValue(tickerFunction.Key,
                             out var requestInfo))
                {
                    var exampleJson = string.IsNullOrWhiteSpace(requestInfo.RequestExampleJson)
                        ? null
                        : requestInfo.RequestExampleJson;
                    yield return (tickerFunction.Key, (requestInfo.RequestType ?? string.Empty, exampleJson, tickerFunction.Priority));
                }
                else
                {
                    yield return (tickerFunction.Key, (string.Empty, null, tickerFunction.Priority));
                }
            }
        }
    }
}
