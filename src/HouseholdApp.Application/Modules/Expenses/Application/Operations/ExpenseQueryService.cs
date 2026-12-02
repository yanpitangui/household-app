using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Households.Application.Ports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Time;
using System.Linq.Expressions;
using Marten;
using Marten.Services.BatchQuerying;
using Marten.Linq.MatchesSql;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

public sealed class ExpenseQueryService(
    IQuerySession querySession,
    IUserQuery userQuery,
    IHouseholdQueries householdQueries,
    TimeProvider timeProvider,
    IHouseholdClock householdClock) : IExpenseQueries
{
    private const int RecentLimit = 30;
    private const int RecentMarkerCap = 100;

    // Three round trips: the ledger and groups, then everything that needs the live group ids in one batch, then the
    // installments of the plans the timeline and Upcoming show.
    public async Task<ExpensesIndex> GetExpensesIndexAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var (ledger, groups) = await LoadLedgerAsync(householdId, ct);
        var active = groups.Select(g => g.Id).ToHashSet();
        var byId = groups.ToDictionary(g => g.Id);
        var pairs = LivePairs(ledger, active);
        // Membership lives in another module's tables, on its own connection, so it loads while the batch runs.
        var membersTask = CurrentMemberIdsAsync(householdId, pairs, ct);

        var batch = querySession.CreateBatchQuery();
        var latest = groups.ToDictionary(
            g => g.Id, g => batch.Query(new LatestExpenseInGroup { HouseholdId = householdId, GroupId = g.Id }));
        var categoriesTask = QueueCategories(batch, householdId);
        var pendingRecent = QueueRecent(batch, new TimelineScope(householdId, null, active.ToList(), HomeMarker(ledger, active)));
        var extras = QueueIndexExtras(batch, householdId, active);
        await batch.Execute(ct);

        var recent = await ResolveRecentAsync(pendingRecent);
        var upcomingPlans = (await extras.Plans).Where(p => active.Contains(p.ExpenseGroupId)).ToList();
        var (plans, links) = await LoadPlanDetailsAsync(recent.Expenses, upcomingPlans, ct);
        var upcoming = BuildUpcoming(
            upcomingPlans, links, (await extras.Templates).Where(t => active.Contains(t.ExpenseGroupId)).ToList(),
            timeProvider.GetUtcNow(), await householdClock.TodayAsync(householdId, ct),
            await householdClock.ZoneAsync(householdId, ct), viewerId);

        var profileMap = await LoadProfilesAsync(
            PairUserIds(pairs)
                .Concat(TimelineUserIds(recent.Expenses, recent.Settlements))
                .Concat(UpcomingPayerIds(upcoming))
                .Distinct(), ct);
        var currentMembers = await membersTask;
        var cards = new List<GroupCard>();
        foreach (var g in groups)
        {
            var last = await latest[g.Id];
            cards.Add(new GroupCard(
                g.Id, g.Name,
                ToViewerBalances(pairs.Where(p => p.GroupId == g.Id), viewerId, profileMap, currentMembers),
                last?.Description, last?.Date, GroupIcons.Display(g.Icon)));
        }

        var (expenses, settlements) = MapTimeline(
            recent.Expenses, recent.Settlements, profileMap, byId, plans, ToCategoryMap(await categoriesTask),
            isHome: true);
        var home = new ExpensesHome(
            ToViewerBalances(pairs, viewerId, profileMap, currentMembers), cards, expenses, settlements,
            recent.HasOlder, recent.FirstOlderCursor);
        return new ExpensesIndex(
            home, NameUpcoming(upcoming, byId, profileMap), (int)await extras.Uncategorized);
    }

    private sealed record PendingIndexExtras(
        Task<IReadOnlyList<InstallmentPlanDocument>> Plans,
        Task<IReadOnlyList<RecurringExpenseDocument>> Templates,
        Task<long> Uncategorized);

    // Upcoming's plans and templates, and the uncategorized count.
    private static PendingIndexExtras QueueIndexExtras(IBatchedQuery batch, Guid householdId, IReadOnlySet<Guid> activeGroups)
    {
        var plans = batch.Query<InstallmentPlanDocument>()
            .Where(p => p.HouseholdId == householdId && p.Status == InstallmentPlanStatus.Active)
            .ToList();
        var templates = batch.Query<RecurringExpenseDocument>()
            .Where(t => t.HouseholdId == householdId && t.Status == RecurringExpenseStatus.Active)
            .ToList();
        return new PendingIndexExtras(plans, templates, QueueUncategorizedCount(batch, householdId, activeGroups.ToList()));
    }

    private static Task<long> QueueUncategorizedCount(IBatchedQuery batch, Guid householdId, List<Guid> groupIds) =>
        groupIds.Count == 0
            ? Task.FromResult(0L)
            : batch.Query<ExpenseReadModel>()
                .Count(e => e.HouseholdId == householdId && !e.IsVoided && e.CategoryId == null
                    && e.ExpenseGroupId.IsOneOf(groupIds));

    private static Task<IReadOnlyList<ExpenseCategoryDocument>> QueueCategories(IBatchedQuery batch, Guid householdId) =>
        batch.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToList();

    private static Dictionary<Guid, ExpenseCategoryDto> ToCategoryMap(IEnumerable<ExpenseCategoryDocument> docs) =>
        docs.ToDictionary(c => c.Id, ExpenseCategoryService.ToDto);

    public async Task<GroupPage?> GetGroupPageAsync(
        Guid householdId, Guid groupId, Guid viewerId, CancellationToken ct = default)
    {
        var batch = querySession.CreateBatchQuery();
        var groupTask = batch.Load<ExpenseGroupDocument>(groupId);
        var ledgerTask = batch.Load<HouseholdLedger>(householdId);
        await batch.Execute(ct);

        var group = await groupTask;
        if (group is null || group.HouseholdId != householdId || group.DeletedAt is not null) return null;

        var ledger = await ledgerTask;
        var pairs = (ledger?.Pairs ?? []).Where(p => p.GroupId == groupId).ToList();
        var marker = ledger?.GroupSettledAt.TryGetValue(groupId, out var at) == true ? at : (DateTimeOffset?)null;

        var recentBatch = querySession.CreateBatchQuery();
        var pendingRecent = QueueRecent(recentBatch, new TimelineScope(householdId, groupId, [], marker));
        var categoriesTask = QueueCategories(recentBatch, householdId);
        await recentBatch.Execute(ct);
        var recent = await ResolveRecentAsync(pendingRecent);

        var profileMap = await LoadProfilesAsync(
            TimelineUserIds(recent.Expenses, recent.Settlements)
                .Concat(pairs.SelectMany(p => new[] { p.UserId1, p.UserId2 }))
                .Distinct(), ct);

        var currentMembers = await CurrentMemberIdsAsync(householdId, pairs, ct);
        // GroupName stays null: the page header already names the group.
        var (plans, _) = await LoadPlanDetailsAsync(recent.Expenses, [], ct);
        var (expenses, settlements) = MapTimeline(
            recent.Expenses, recent.Settlements, profileMap, null, plans, ToCategoryMap(await categoriesTask), isHome: false);
        return new GroupPage(
            group.Id, group.Name, ToViewerBalances(pairs, viewerId, profileMap, currentMembers), expenses, settlements,
            recent.HasOlder, recent.FirstOlderCursor, GroupIcons.Display(group.Icon));
    }

    public async Task<TimelinePage> GetOlderTimelineAsync(
        Guid householdId, Guid? groupId, string? cursor, int pageSize = 30, CancellationToken ct = default)
    {
        var (ledger, groups) = await LoadLedgerAsync(householdId, ct);
        TimelineScope scope;
        if (groupId is { } g)
        {
            if (groups.All(x => x.Id != g)) return new TimelinePage([], [], null);
            scope = new TimelineScope(householdId, g, [],
                ledger.GroupSettledAt.TryGetValue(g, out var at) ? at : null);
        }
        else
        {
            var active = groups.Select(x => x.Id).ToHashSet();
            scope = new TimelineScope(householdId, null, active.ToList(), HomeMarker(ledger, active));
        }

        var start = TimelineCursor.Decode(cursor);
        // A capped Recent continues after the marker first, then moves on to the entries before it.
        var window = start.InRecent && scope.Marker is { } marker
            ? Window.FromMarker(marker)
            : Window.BeforeMarker(scope.Marker);
        var batch = querySession.CreateBatchQuery();
        var expensesTask = QueueExpenses(batch, scope, window, start.Expense, pageSize + 1);
        var settlementsTask = QueueSettlements(batch, scope, window, start.Settlement, pageSize + 1);
        // Read only when this page ends Recent without filling up; it rides along so it never costs a round trip.
        var beforeMarker = start.InRecent && scope.Marker is { } settledAt ? QueueEntriesBefore(batch, scope, settledAt) : null;
        var categoriesTask = QueueCategories(batch, householdId);
        await batch.Execute(ct);
        var expenseModels = (await expensesTask).ToList();
        var settlementModels = (await settlementsTask).ToList();

        var (keptE, keptS) = MergeTake(expenseModels, settlementModels, pageSize);
        var hasMore = expenseModels.Count + settlementModels.Count > keptE.Count + keptS.Count;
        string? next = null;
        if (hasMore)
        {
            next = TimelineCursor.Encode(
                keptE.Count > 0 ? TimelineCursor.PointOf(keptE[^1]) : start.Expense,
                keptS.Count > 0 ? TimelineCursor.PointOf(keptS[^1]) : start.Settlement,
                start.InRecent);
        }
        else if (beforeMarker is not null && await beforeMarker.AnyAsync())
        {
            next = TimelineCursor.StartOfOlder;
        }

        var profileMap = await LoadProfilesAsync(TimelineUserIds(keptE, keptS).Distinct(), ct);
        var (plans, _) = await LoadPlanDetailsAsync(keptE, [], ct);
        var (expenses, settlements) = MapTimeline(
            keptE, keptS, profileMap, groups.ToDictionary(x => x.Id), plans, ToCategoryMap(await categoriesTask),
            isHome: groupId is null,
            nameGroups: groupId is null);
        return new TimelinePage(expenses, settlements, next);
    }

    // "All settled up" must not sit next to a non-zero balance, so the household marker applies only while the
    // non-deleted groups net to zero for every pair.
    private static DateTimeOffset? HomeMarker(HouseholdLedger ledger, ISet<Guid> activeGroups) =>
        ledger.Pairs.Where(p => activeGroups.Contains(p.GroupId))
            .GroupBy(p => (p.UserId1, p.UserId2))
            .Any(g => g.Sum(p => p.Cents) != 0)
            ? null
            : ledger.HouseholdSettledAt;

    private sealed record PendingEntriesBefore(
        Task<IReadOnlyList<ExpenseReadModel>> Expenses, Task<IReadOnlyList<SettlementReadModel>> Settlements)
    {
        public async Task<bool> AnyAsync() => (await Expenses).Count > 0 || (await Settlements).Count > 0;
    }

    private static PendingEntriesBefore QueueEntriesBefore(IBatchedQuery batch, TimelineScope scope, DateTimeOffset marker) =>
        new(QueueExpenses(batch, scope, Window.BeforeMarker(marker), null, 1),
            QueueSettlements(batch, scope, Window.BeforeMarker(marker), null, 1));

    // Home rows carry the group name as a chip; the group page's header already names the group.
    private static (List<ExpenseListItem>, List<SettlementListItem>) MapTimeline(
        IReadOnlyList<ExpenseReadModel> expenseModels,
        IReadOnlyList<SettlementReadModel> settlementModels,
        Dictionary<Guid, UserProfile> profileMap,
        Dictionary<Guid, ExpenseGroupDocument>? groups,
        Dictionary<Guid, InstallmentPlanSummary> plans,
        Dictionary<Guid, ExpenseCategoryDto> categories,
        bool isHome,
        bool nameGroups = true)
    {
        ExpenseListParticipantDto Participant(Guid userId, long cents) => new(
            userId,
            profileMap.GetValueOrDefault(userId)?.DisplayName ?? "?",
            cents,
            profileMap.GetValueOrDefault(userId)?.PictureUrl);

        ExpenseGroupDocument? GroupOf(Guid? groupId) =>
            nameGroups && groups is not null && groupId is { } id ? groups.GetValueOrDefault(id) : null;

        var expenses = expenseModels.Select(e => new ExpenseListItem(
            e.Id, e.Description, e.Date, e.TotalCents,
            e.FundingSources.Select(f => Participant(f.UserId, f.Cents)).ToList(),
            e.Allocations.Select(a => Participant(a.UserId, a.Cents)).ToList(),
            GroupOf(e.ExpenseGroupId)?.Name,
            e.RecordedAt,
            GroupOf(e.ExpenseGroupId) is { } g ? GroupIcons.Display(g.Icon) : null,
            e.Installment,
            e.InstallmentPlanId is { } pid ? plans.GetValueOrDefault(pid) : null,
            Category: CategoryOf(categories, e.CategoryId))).ToList();

        var settlements = settlementModels.Select(s =>
        {
            if (isHome && s.IsHouseholdLead)
            {
                var cash = s.HouseholdSettlementCents ?? s.Cents;
                return new SettlementListItem(
                    s.Id, s.Date, Participant(s.PayerId, cash), Participant(s.RecipientId, cash), cash,
                    GroupName: null, IsHouseholdSettle: true, IsOffset: false);
            }

            return new SettlementListItem(
                s.Id, s.Date, Participant(s.PayerId, s.Cents), Participant(s.RecipientId, s.Cents), s.Cents,
                GroupOf(s.ExpenseGroupId)?.Name,
                IsHouseholdSettle: s.HouseholdSettlementId is not null,
                IsOffset: s.IsOffset);
        }).ToList();

        return (expenses, settlements);
    }

    // Installment rows show the whole plan's progress, so the summaries for the plans on the page load in one pass.
    // One round trip for both: the summaries of the plans the timeline shows, and the installment links of the plans
    // Upcoming shows. Both read the same installments.
    private async Task<(Dictionary<Guid, InstallmentPlanSummary> Summaries, IReadOnlyList<InstallmentLink> UpcomingLinks)>
        LoadPlanDetailsAsync(
            IEnumerable<ExpenseReadModel> timeline, IReadOnlyCollection<InstallmentPlanDocument> upcomingPlans,
            CancellationToken ct)
    {
        var timelinePlanIds = timeline.Where(e => e.InstallmentPlanId is not null)
            .Select(e => e.InstallmentPlanId!.Value).Distinct().ToList();
        var upcomingPlanIds = upcomingPlans.Select(p => p.Id).ToHashSet();
        var planIds = timelinePlanIds.Union(upcomingPlanIds).ToList();
        if (planIds.Count == 0) return ([], []);

        var batch = querySession.CreateBatchQuery();
        var plansTask = timelinePlanIds.Count == 0
            ? Task.FromResult<IReadOnlyList<InstallmentPlanDocument>>([])
            : batch.LoadMany<InstallmentPlanDocument>().ById(timelinePlanIds.ToArray());
        var installmentsTask = batch.Query<ExpenseReadModel>()
            .Where(e => e.InstallmentPlanId != null && e.InstallmentPlanId.Value.IsOneOf(planIds))
            .ToList();
        await batch.Execute(ct);

        var installments = await installmentsTask;
        var summaries = (await plansTask).ToDictionary(
            p => p.Id,
            p => InstallmentPlanSummaries.Build(p, installments.Where(e => e.InstallmentPlanId == p.Id).ToList()));
        var links = installments
            .Where(e => upcomingPlanIds.Contains(e.InstallmentPlanId!.Value))
            .Select(e => e.Installment!)
            .ToList();
        return (summaries, links);
    }

    private static IEnumerable<Guid> TimelineUserIds(
        IEnumerable<ExpenseReadModel> expenses, IEnumerable<SettlementReadModel> settlements) =>
        expenses.SelectMany(e => e.FundingSources.Select(f => f.UserId).Concat(e.Allocations.Select(a => a.UserId)))
            .Concat(settlements.SelectMany(s => new[] { s.PayerId, s.RecipientId }));

    private sealed record TimelineScope(
        Guid HouseholdId, Guid? GroupId, IReadOnlyList<Guid> ActiveGroupIds, DateTimeOffset? Marker);

    private sealed record RecentTimeline(
        List<ExpenseReadModel> Expenses, List<SettlementReadModel> Settlements, bool HasOlder, string? FirstOlderCursor);

    private sealed record PendingRecent(
        DateTimeOffset? Marker,
        Task<IReadOnlyList<ExpenseReadModel>> Expenses,
        Task<IReadOnlyList<SettlementReadModel>> Settlements,
        PendingEntriesBefore? EntriesBefore);

    // Recent starts at the settled-up marker (capped at 100 rows), so the payment that zeroed the balances heads the
    // list; without a marker it is the latest 30. Older continues from where Recent ends. It is queued on the page's
    // batch; the check for entries before the marker rides along and is read only when Recent is not capped.
    private static PendingRecent QueueRecent(IBatchedQuery batch, TimelineScope scope)
    {
        if (scope.Marker is { } marker)
        {
            var window = Window.FromMarker(marker);
            return new PendingRecent(
                marker,
                QueueExpenses(batch, scope, window, null, RecentMarkerCap + 1),
                QueueSettlements(batch, scope, window, null, RecentMarkerCap + 1),
                QueueEntriesBefore(batch, scope, marker));
        }

        return new PendingRecent(
            null,
            QueueExpenses(batch, scope, Window.All, null, RecentLimit + 1),
            QueueSettlements(batch, scope, Window.All, null, RecentLimit + 1),
            null);
    }

    private static async Task<RecentTimeline> ResolveRecentAsync(PendingRecent pending)
    {
        var fetchedE = (await pending.Expenses).ToList();
        var fetchedS = (await pending.Settlements).ToList();

        if (pending.EntriesBefore is { } before)
        {
            var (markE, markS) = MergeTake(fetchedE, fetchedS, RecentMarkerCap);
            if (fetchedE.Count + fetchedS.Count > markE.Count + markS.Count)
            {
                var capped = TimelineCursor.Encode(
                    markE.Count > 0 ? TimelineCursor.PointOf(markE[^1]) : null,
                    markS.Count > 0 ? TimelineCursor.PointOf(markS[^1]) : null,
                    inRecent: true);
                return new RecentTimeline(markE, markS, true, capped);
            }

            return new RecentTimeline(markE, markS, await before.AnyAsync(), null);
        }

        var (keptE, keptS) = MergeTake(fetchedE, fetchedS, RecentLimit);
        var more = fetchedE.Count + fetchedS.Count > keptE.Count + keptS.Count;
        var cursor = more
            ? TimelineCursor.Encode(
                keptE.Count > 0 ? TimelineCursor.PointOf(keptE[^1]) : null,
                keptS.Count > 0 ? TimelineCursor.PointOf(keptS[^1]) : null)
            : null;
        return new RecentTimeline(keptE, keptS, more, cursor);
    }

    private readonly record struct Window(DateTimeOffset? RecordedAfter, DateTimeOffset? RecordedAtOrBefore)
    {
        public static Window All => new(null, null);
        // PostgreSQL keeps microseconds while .NET ticks are 100ns, so the stored and parameter values can differ
        // by up to 1µs; the boundary sits that much before the marker so the events that set it land in Recent.
        private static readonly TimeSpan Precision = TimeSpan.FromTicks(10);

        public static Window FromMarker(DateTimeOffset at) => new(at - Precision, null);
        public static Window BeforeMarker(DateTimeOffset? at) => new(null, at - Precision);
    }

    private const string Keyset =
        "((d.data ->> 'Date')::timestamptz < ? OR ((d.data ->> 'Date')::timestamptz = ? AND d.id < ?))";

    // Null when the scope can hold no expenses: the household view with no live groups.
    private static List<Expression<Func<ExpenseReadModel, bool>>>? ExpenseFilters(
        TimelineScope scope, Window window, KeysetPoint? after)
    {
        var householdId = scope.HouseholdId;
        var filters = new List<Expression<Func<ExpenseReadModel, bool>>>();
        if (scope.GroupId is { } groupId)
        {
            filters.Add(e => e.HouseholdId == householdId && e.ExpenseGroupId == groupId && !e.IsVoided);
        }
        else
        {
            var active = scope.ActiveGroupIds.ToList();
            if (active.Count == 0) return null;
            filters.Add(e => e.HouseholdId == householdId && !e.IsVoided && active.Contains(e.ExpenseGroupId));
        }

        if (window.RecordedAfter is { } rAfter) filters.Add(e => e.RecordedAt > rAfter);
        if (window.RecordedAtOrBefore is { } rUpTo) filters.Add(e => e.RecordedAt <= rUpTo);
        if (after is { } k) filters.Add(e => e.MatchesSql(Keyset, k.Date.ToUniversalTime(), k.Date.ToUniversalTime(), k.Id));
        return filters;
    }

    private static List<Expression<Func<SettlementReadModel, bool>>> SettlementFilters(
        TimelineScope scope, Window window, KeysetPoint? after)
    {
        var householdId = scope.HouseholdId;
        var filters = new List<Expression<Func<SettlementReadModel, bool>>>();
        if (scope.GroupId is { } groupId)
        {
            filters.Add(s => s.HouseholdId == householdId && s.ExpenseGroupId == groupId);
        }
        else
        {
            // Household settles appear once, as their lead leg; the legs per group stay on the group pages.
            var active = scope.ActiveGroupIds.ToList();
            filters.Add(active.Count == 0
                ? s => s.HouseholdId == householdId && s.IsHouseholdLead
                : s => s.HouseholdId == householdId
                    && (s.IsHouseholdLead
                        || (s.HouseholdSettlementId == null && active.Contains(s.ExpenseGroupId!.Value))));
        }

        if (window.RecordedAfter is { } rAfter) filters.Add(s => s.RecordedAt > rAfter);
        if (window.RecordedAtOrBefore is { } rUpTo) filters.Add(s => s.RecordedAt <= rUpTo);
        if (after is { } k) filters.Add(s => s.MatchesSql(Keyset, k.Date.ToUniversalTime(), k.Date.ToUniversalTime(), k.Id));
        return filters;
    }

    // Newest first, ties broken by id, matching the keyset cursor.
    private static Task<IReadOnlyList<ExpenseReadModel>> QueueExpenses(
        IBatchedQuery batch, TimelineScope scope, Window window, KeysetPoint? after, int? take)
    {
        var filters = ExpenseFilters(scope, window, after);
        if (filters is null) return Task.FromResult<IReadOnlyList<ExpenseReadModel>>([]);
        var q = batch.Query<ExpenseReadModel>();
        foreach (var f in filters) q = q.Where(f);
        IBatchedQueryable<ExpenseReadModel> ordered = q.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id);
        return (take is { } n ? ordered.Take(n) : ordered).ToList();
    }

    private static Task<IReadOnlyList<SettlementReadModel>> QueueSettlements(
        IBatchedQuery batch, TimelineScope scope, Window window, KeysetPoint? after, int? take)
    {
        var q = batch.Query<SettlementReadModel>();
        foreach (var f in SettlementFilters(scope, window, after)) q = q.Where(f);
        IBatchedQueryable<SettlementReadModel> ordered = q.OrderByDescending(s => s.Date).ThenByDescending(s => s.Id);
        return (take is { } n ? ordered.Take(n) : ordered).ToList();
    }

    // Takes the first <count> rows in ExpenseTimeline order (UTC day, payments first within a day) while keeping each
    // source's own Date/Id order, so the kept rows of a source are always a prefix of its keyset order and the
    // per-source cursors stay exact.
    private static (List<ExpenseReadModel>, List<SettlementReadModel>) MergeTake(
        List<ExpenseReadModel> expenses, List<SettlementReadModel> settlements, int count)
    {
        List<ExpenseReadModel> keptE = [];
        List<SettlementReadModel> keptS = [];
        int i = 0, j = 0;
        while (keptE.Count + keptS.Count < count && (i < expenses.Count || j < settlements.Count))
        {
            var takeExpense = j >= settlements.Count
                || (i < expenses.Count && DayOf(expenses[i].Date) > DayOf(settlements[j].Date));
            if (takeExpense) keptE.Add(expenses[i++]);
            else keptS.Add(settlements[j++]);
        }

        return (keptE, keptS);
    }

    private static DateOnly DayOf(DateTimeOffset date) => DateOnly.FromDateTime(date.UtcDateTime);

    public async Task<IReadOnlyList<MemberBalance>> GetBalancesAsync(
        Guid householdId, Guid viewerId, Guid? groupId = null, CancellationToken ct = default)
    {
        var (ledger, groups) = await LoadLedgerAsync(householdId, ct);
        var pairs = LivePairs(ledger, groups.Select(g => g.Id).ToHashSet(), groupId);
        var profileMap = await LoadProfilesAsync(PairUserIds(pairs), ct);
        return ToViewerBalances(pairs, viewerId, profileMap, await CurrentMemberIdsAsync(householdId, pairs, ct));
    }

    internal static List<PairEntry> LivePairs(HouseholdLedger ledger, IReadOnlySet<Guid> activeGroupIds, Guid? groupId = null) =>
        ledger.Pairs
            .Where(p => activeGroupIds.Contains(p.GroupId) && (groupId is null || p.GroupId == groupId))
            .ToList();

    internal static IEnumerable<Guid> PairUserIds(IEnumerable<PairEntry> pairs) =>
        pairs.SelectMany(p => new[] { p.UserId1, p.UserId2 }).Distinct();

    public async Task<SettlementPreview> PreviewHouseholdSettlementAsync(
        Guid householdId, Guid payerId, Guid recipientId, long cents, CancellationToken ct = default)
    {
        var (ledger, groups) = await LoadLedgerAsync(householdId, ct);
        var byId = groups.ToDictionary(g => g.Id);
        var split = SettlementSplitter.Split(ledger.DebtsBetween(payerId, recipientId, byId.Keys.ToHashSet()), cents);
        return new SettlementPreview(
            split.Legs.Select(l => new SettlementPreviewLeg(
                l.GroupId, byId[l.GroupId].Name, l.Cents, l.IsOffset, GroupIcons.Display(byId[l.GroupId].Icon))).ToList(),
            split.OwedCents,
            split.Error);
    }

    private async Task<(HouseholdLedger Ledger, List<ExpenseGroupDocument> ActiveGroups)> LoadLedgerAsync(
        Guid householdId, CancellationToken ct)
    {
        var batch = querySession.CreateBatchQuery();
        var ledgerTask = batch.Load<HouseholdLedger>(householdId);
        var groupsTask = batch.Query(new ExpenseGroupsForHousehold { HouseholdId = householdId });
        await batch.Execute(ct);
        return ((await ledgerTask) ?? new HouseholdLedger { Id = householdId }, (await groupsTask).ToList());
    }

    // Each pair is read from the viewer's side (PairEntry: positive = UserId2 owes UserId1) and summed across
    // groups, so a positive balance means that member owes the viewer.
    internal static List<MemberBalance> ToViewerBalances(
        IEnumerable<PairEntry> pairs, Guid viewerId, Dictionary<Guid, UserProfile> profileMap,
        IReadOnlySet<Guid> currentMembers) =>
        pairs
            .Where(p => p.UserId1 == viewerId || p.UserId2 == viewerId)
            .Select(p => p.UserId1 == viewerId ? (Other: p.UserId2, Cents: p.Cents) : (Other: p.UserId1, Cents: -p.Cents))
            .GroupBy(b => b.Other)
            .Select(g => (Other: g.Key, Cents: g.Sum(b => b.Cents)))
            .Where(b => b.Cents != 0)
            .Select(b => new MemberBalance(
                b.Other,
                profileMap.TryGetValue(b.Other, out var prof) ? prof.DisplayName : "Unknown",
                b.Cents,
                prof?.PictureUrl,
                IsFormerMember: !currentMembers.Contains(b.Other)))
            .OrderByDescending(b => Math.Abs(b.Cents))
            .ToList();

    // Membership is looked up only when there are balances to tag; anyone in the ledger outside it is a Former Member.
    private async Task<IReadOnlySet<Guid>> CurrentMemberIdsAsync(Guid householdId, IReadOnlyCollection<PairEntry> pairs, CancellationToken ct) =>
        pairs.Count == 0
            ? new HashSet<Guid>()
            : (await householdQueries.GetMembersAsync(householdId, ct)).Select(m => m.UserId).ToHashSet();

    private async Task<Dictionary<Guid, UserProfile>> LoadProfilesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var profiles = await userQuery.GetByIdsAsync(userIds, ct);
        return profiles.ToDictionary(p => p.Id);
    }

    public async Task<InstallmentPlanPage?> GetInstallmentPlanPageAsync(
        Guid householdId, Guid planId, Guid viewerId, CancellationToken ct = default)
    {
        var plan = await querySession.LoadAsync<InstallmentPlanDocument>(planId, ct);
        if (plan is null || plan.HouseholdId != householdId) return null;
        var group = await querySession.LoadAsync<ExpenseGroupDocument>(plan.ExpenseGroupId, ct);
        if (group is null || group.DeletedAt is not null) return null;

        var installments = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.InstallmentPlanId == planId).ToListAsync(ct);
        var summary = InstallmentPlanSummaries.Build(plan, installments.ToList());

        // The split shown is the one the next monthly installment will use (the last one once nothing remains);
        // the monthly share comes from installment 1 onward.
        var nextNumber = summary.Slots.FirstOrDefault(s => s.Status == InstallmentSlotStatus.Upcoming)?.Number
            ?? plan.Count + 1;
        var terms = plan.ToTerms();
        var shown = terms.Allocations(plan.Segments, Math.Clamp(nextNumber, 1, plan.Count));

        // Each member's cents over the installments still to come, ordered by user id so that the Early Payoff
        // preview breaks rounding ties the same way InstallmentSchedule.Distribute does.
        var remaining = terms.RemainingShares(plan.Segments, nextNumber)
            .Select(a => (a.UserId, a.Cents))
            .ToList();

        var profiles = await LoadProfilesAsync(
            shown.Select(a => a.UserId).Concat(remaining.Select(a => a.UserId)).Append(plan.PayerId).Distinct(), ct);
        var split = shown.Select(a => new ExpenseListParticipantDto(
            a.UserId, profiles.GetValueOrDefault(a.UserId)?.DisplayName ?? "?", a.Cents,
            profiles.GetValueOrDefault(a.UserId)?.PictureUrl)).ToList();

        return new InstallmentPlanPage(
            summary, householdId, plan.ExpenseGroupId, group.Name, GroupIcons.Display(group.Icon),
            plan.PayerId, profiles.GetValueOrDefault(plan.PayerId)?.DisplayName ?? "?", plan.TotalCents,
            plan.PurchaseDate, plan.FirstDate, split,
            shown.FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0,
            nextNumber, plan.PayoffCents,
            remaining.Select(a => new ExpenseListParticipantDto(
                a.UserId, profiles.GetValueOrDefault(a.UserId)?.DisplayName ?? "?", a.Cents,
                profiles.GetValueOrDefault(a.UserId)?.PictureUrl)).ToList(),
            plan.DownPaymentCents, plan.CategoryId);
    }

    public async Task<RecurringExpensePage?> GetRecurringExpensePageAsync(
        Guid householdId, Guid recurringExpenseId, Guid viewerId, CancellationToken ct = default)
    {
        var template = await querySession.LoadAsync<RecurringExpenseDocument>(recurringExpenseId, ct);
        if (template is null || template.HouseholdId != householdId) return null;
        var group = await querySession.LoadAsync<ExpenseGroupDocument>(template.ExpenseGroupId, ct);
        if (group is null || group.HouseholdId != householdId || group.DeletedAt is not null) return null;

        var linked = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.RecurringExpenseId == recurringExpenseId)
            .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id)
            .Take(12).ToListAsync(ct);
        var userIds = template.FundingSources.Select(f => f.UserId)
            .Concat(template.Allocations.Select(a => a.UserId))
            .Concat(linked.SelectMany(e => e.FundingSources.Select(f => f.UserId)
                .Concat(e.Allocations.Select(a => a.UserId)))).Distinct();
        var profiles = await LoadProfilesAsync(userIds, ct);
        ExpenseListParticipantDto Participant(Guid id, long cents) => new(
            id, profiles.GetValueOrDefault(id)?.DisplayName ?? "?", cents,
            profiles.GetValueOrDefault(id)?.PictureUrl);
        var split = template.Allocations.Select(a => Participant(a.UserId, a.Cents)).ToList();
        var payer = template.FundingSources.FirstOrDefault();
        var categories = await LoadCategoriesAsync(householdId, ct);
        var rows = linked.Select(e => new ExpenseListItem(
            e.Id, e.Description, e.Date, e.TotalCents,
            e.FundingSources.Select(f => Participant(f.UserId, f.Cents)).ToList(),
            e.Allocations.Select(a => Participant(a.UserId, a.Cents)).ToList(),
            group.Name, e.RecordedAt, GroupIcons.Display(group.Icon),
            IsVoided: e.IsVoided, IsCorrection: e.CorrectedFromExpenseId is not null,
            Category: CategoryOf(categories, e.CategoryId))).ToList();
        var total = template.FundingSources.Sum(f => f.Cents);
        return new RecurringExpensePage(
            template.Id, householdId, template.Description, template.Schedule,
            template.Status, template.NextOccurrenceAt,
            group.Id, group.Name, GroupIcons.Display(group.Icon), payer?.UserId ?? Guid.Empty,
            payer is null ? "?" : profiles.GetValueOrDefault(payer.UserId)?.DisplayName ?? "?",
            total, split, template.Allocations.FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0, rows,
            template.CategoryId);
    }

    public async Task<UpcomingSummary> GetUpcomingAsync(
        Guid householdId, Guid? groupId, Guid viewerId, CancellationToken ct = default)
    {
        var batch = querySession.CreateBatchQuery();
        var groupsTask = batch.Query(new ExpenseGroupsForHousehold { HouseholdId = householdId });
        var plansTask = batch.Query<InstallmentPlanDocument>()
            .Where(p => p.HouseholdId == householdId && p.Status == InstallmentPlanStatus.Active)
            .ToList();
        var templatesTask = batch.Query<RecurringExpenseDocument>()
            .Where(t => t.HouseholdId == householdId && t.Status == RecurringExpenseStatus.Active)
            .ToList();
        await batch.Execute(ct);

        var groups = (await groupsTask).ToDictionary(g => g.Id);
        bool InScope(Guid g) => groups.ContainsKey(g) && (groupId is null || groupId == g);
        var plans = (await plansTask).Where(p => InScope(p.ExpenseGroupId)).ToList();
        var templates = (await templatesTask).Where(t => InScope(t.ExpenseGroupId)).ToList();
        var links = await LoadPlanLinksAsync(querySession, plans, ct);

        var summary = BuildUpcoming(
            plans, links, templates, timeProvider.GetUtcNow(), await householdClock.TodayAsync(householdId, ct),
            await householdClock.ZoneAsync(householdId, ct), viewerId);
        if (summary.Items.Count == 0) return UpcomingSummary.Empty;

        return NameUpcoming(summary, groups, await LoadProfilesAsync(UpcomingPayerIds(summary), ct));
    }

    // Only the link is read: Upcoming needs which numbers exist, not the whole Expense documents.
    internal static async Task<IReadOnlyList<InstallmentLink>> LoadPlanLinksAsync(
        IQuerySession session, IReadOnlyCollection<InstallmentPlanDocument> plans, CancellationToken ct)
    {
        if (plans.Count == 0) return [];
        var planIds = plans.Select(p => p.Id).ToList();
        return await session.Query<ExpenseReadModel>()
            .Where(e => e.InstallmentPlanId != null && e.InstallmentPlanId.Value.IsOneOf(planIds))
            .Select(e => e.Installment!)
            .ToListAsync(ct);
    }

    internal static UpcomingSummary BuildUpcoming(
        IReadOnlyList<InstallmentPlanDocument> plans, IReadOnlyList<InstallmentLink> links,
        IReadOnlyList<RecurringExpenseDocument> templates, DateTimeOffset now, DateOnly today, TimeZoneInfo zone,
        Guid viewerId)
    {
        var withCreated = plans.Select(p => (p, links
                .Where(l => l is { IsPayoff: false } && l.PlanId == p.Id)
                .Select(l => l.Number).ToHashSet()))
            .ToList();
        var recurring = templates.Select(t => new RecurringTemplate(
            t.Id, t.Description, t.ExpenseGroupId, t.Schedule, t.FundingSources, t.Allocations)).ToList();
        return UpcomingBuilder.Build(withCreated, recurring, now, today, zone, viewerId);
    }

    internal static IEnumerable<Guid> UpcomingPayerIds(UpcomingSummary summary) =>
        summary.Items.Select(i => i.PayerId).Distinct();

    internal static UpcomingSummary NameUpcoming(
        UpcomingSummary summary, IReadOnlyDictionary<Guid, ExpenseGroupDocument> groups,
        IReadOnlyDictionary<Guid, UserProfile> profiles)
    {
        if (summary.Items.Count == 0) return UpcomingSummary.Empty;
        var named = summary.Items.Select(i => i with
        {
            GroupName = groups[i.GroupId].Name,
            GroupIcon = GroupIcons.Display(groups[i.GroupId].Icon),
            PayerName = profiles.GetValueOrDefault(i.PayerId)?.DisplayName
        }).ToList();
        return summary with { Items = named };
    }

    public async Task<ExpenseDetail?> GetExpenseAsync(Guid expenseId, CancellationToken ct = default)
    {
        var e = await querySession.LoadAsync<ExpenseReadModel>(expenseId, ct);
        if (e is null) return null;
        return new ExpenseDetail(
            e.Id, e.HouseholdId, e.ExpenseGroupId, e.Description, e.Date,
            e.TotalCents, e.IsVoided, e.VoidReason,
            e.FundingSources.Select(f => new FundingSourceDto(f.UserId, f.Cents)).ToList(),
            e.Allocations.Select(a => new AllocationDto(a.UserId, a.Cents)).ToList(),
            e.RecordedAt, e.Installment, e.RecurringExpenseId, e.CategoryId);
    }

    public async Task<ExpenseSheet?> GetExpenseSheetAsync(Guid householdId, Guid expenseId, CancellationToken ct = default)
    {
        var e = await querySession.LoadAsync<ExpenseReadModel>(expenseId, ct);
        if (e is null || e.HouseholdId != householdId) return null;
        var group = await querySession.LoadAsync<ExpenseGroupDocument>(e.ExpenseGroupId, ct);
        if (group is null || group.HouseholdId != householdId || group.DeletedAt is not null) return null;

        var profiles = await LoadProfilesAsync(
            e.FundingSources.Select(f => f.UserId).Concat(e.Allocations.Select(a => a.UserId)).Distinct(), ct);
        ExpenseListParticipantDto Participant(Guid id, long cents) => new(
            id, profiles.GetValueOrDefault(id)?.DisplayName ?? "?", cents,
            profiles.GetValueOrDefault(id)?.PictureUrl);

        var item = new ExpenseListItem(
            e.Id, e.Description, e.Date, e.TotalCents,
            e.FundingSources.Select(f => Participant(f.UserId, f.Cents)).ToList(),
            e.Allocations.Select(a => Participant(a.UserId, a.Cents)).ToList(),
            group.Name, e.RecordedAt, GroupIcons.Display(group.Icon), e.Installment,
            IsVoided: e.IsVoided, IsCorrection: e.CorrectedFromExpenseId is not null,
            Category: e.CategoryId is { } cid && await querySession.LoadAsync<ExpenseCategoryDocument>(cid, ct) is { } c
                ? ExpenseCategoryService.ToDto(c) : null);
        return new ExpenseSheet(item, group.Id, e.RecurringExpenseId);
    }

    public async Task<IReadOnlyList<ExpenseGroupSummary>> ListExpenseGroupsAsync(
        Guid householdId, CancellationToken ct = default)
    {
        var groups = await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct);
        return groups.Select(g => new ExpenseGroupSummary(g.Id, g.Name, g.Description, GroupIcons.Display(g.Icon))).ToList();
    }

    public async Task<Guid?> SuggestCategoryAsync(Guid householdId, string description, CancellationToken ct = default)
    {
        var key = DescriptionKey.For(description);
        if (key.Length == 0) return null;
        // Keys are computed in memory, so candidates are narrowed in SQL to categorized expenses first.
        var candidates = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.CategoryId != null)
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.RecordedAt)
            .Select(e => new { e.Description, e.CategoryId })
            .ToListAsync(ct);
        // Same spelling first, then the same stem ("Faxina 12/12" follows "Faxina").
        var stem = DescriptionStem.For(description);
        var match = (candidates.FirstOrDefault(c => DescriptionKey.For(c.Description) == key)
            ?? candidates.FirstOrDefault(c => DescriptionStem.For(c.Description) == stem))?.CategoryId;
        if (match is not { } id) return null;
        var category = await querySession.LoadAsync<ExpenseCategoryDocument>(id, ct);
        return category is { ArchivedAt: null } ? id : null;
    }

    public async Task<int> CountUncategorizedAsync(Guid householdId, CancellationToken ct = default)
    {
        var groupIds = (await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct))
            .Select(g => g.Id).ToList();
        if (groupIds.Count == 0) return 0;
        var batch = querySession.CreateBatchQuery();
        var count = QueueUncategorizedCount(batch, householdId, groupIds);
        await batch.Execute(ct);
        return (int)await count;
    }

    private async Task<Dictionary<Guid, ExpenseCategoryDto>> LoadCategoriesAsync(Guid householdId, CancellationToken ct) =>
        (await querySession.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToListAsync(ct))
        .ToDictionary(c => c.Id, ExpenseCategoryService.ToDto);

    private static ExpenseCategoryDto? CategoryOf(Dictionary<Guid, ExpenseCategoryDto> categories, Guid? id) =>
        id is { } c ? categories.GetValueOrDefault(c) : null;

    public async Task<GroupScheduleCounts> GetGroupScheduleCountsAsync(
        Guid householdId, Guid groupId, CancellationToken ct = default)
    {
        var recurring = await querySession.Query<RecurringExpenseDocument>().CountAsync(
            t => t.HouseholdId == householdId && t.ExpenseGroupId == groupId && t.Status == RecurringExpenseStatus.Active, ct);
        var plans = await querySession.Query<InstallmentPlanDocument>().CountAsync(
            p => p.HouseholdId == householdId && p.ExpenseGroupId == groupId && p.Status == InstallmentPlanStatus.Active, ct);
        return new GroupScheduleCounts(recurring, plans);
    }

    public async Task<IReadOnlyList<PlansAndRecurringRow>> ListPlansAndRecurringAsync(
        Guid householdId, CancellationToken ct = default)
    {
        var groups = (await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct))
            .ToDictionary(g => g.Id);

        var templates = (await querySession.Query<RecurringExpenseDocument>()
                .Where(t => t.HouseholdId == householdId)
                .ToListAsync(ct))
            .Where(t => groups.ContainsKey(t.ExpenseGroupId));
        var plans = (await querySession.Query<InstallmentPlanDocument>()
                .Where(p => p.HouseholdId == householdId)
                .ToListAsync(ct))
            .Where(p => groups.ContainsKey(p.ExpenseGroupId)).ToList();
        var planIds = plans.Select(p => p.Id).ToList();
        var installments = (planIds.Count == 0
                ? []
                : await querySession.Query<ExpenseReadModel>()
                    .Where(e => e.InstallmentPlanId != null && e.InstallmentPlanId.Value.IsOneOf(planIds))
                    .ToListAsync(ct))
            .ToLookup(e => e.InstallmentPlanId);

        var recurringRows = templates.Select(t =>
        {
            var g = groups[t.ExpenseGroupId];
            var active = t.Status == RecurringExpenseStatus.Active;
            return new PlansAndRecurringRow(
                PlansAndRecurringKind.Recurring, t.Id, t.Description, g.Id, g.Name, GroupIcons.Display(g.Icon),
                t.FundingSources.Sum(f => f.Cents),
                t.Status switch
                {
                    RecurringExpenseStatus.Active => PlansAndRecurringBucket.Active,
                    RecurringExpenseStatus.Paused => PlansAndRecurringBucket.Paused,
                    _ => PlansAndRecurringBucket.Ended
                },
                active ? DateOnly.FromDateTime(t.NextOccurrenceAt.UtcDateTime) : null,
                active ? t.NextOccurrenceAt : t.CreatedAt,
                Schedule: t.Schedule, RecurringStatus: t.Status);
        });

        var planRows = plans.Select(p =>
        {
            var g = groups[p.ExpenseGroupId];
            var summary = InstallmentPlanSummaries.Build(p, installments[p.Id].ToList());
            var active = p.Status == InstallmentPlanStatus.Active;
            var next = active
                ? summary.Slots.FirstOrDefault(s => s.Status == InstallmentSlotStatus.Upcoming)?.DueDate
                : null;
            return new PlansAndRecurringRow(
                PlansAndRecurringKind.Plan, p.Id, p.Description, g.Id, g.Name, GroupIcons.Display(g.Icon),
                p.TotalCents,
                active ? PlansAndRecurringBucket.Active : PlansAndRecurringBucket.Ended,
                next,
                next is { } due ? new DateTimeOffset(due, TimeOnly.MinValue, TimeSpan.Zero) : p.EndedAt ?? p.CreatedAt,
                PlanStatus: p.Status, Count: p.Count,
                CreatedCount: summary.Slots.Count(s => s.Status == InstallmentSlotStatus.Created));
        });

        // Ended rows read newest first, so their sort key is negated; the rest run soonest first.
        return recurringRows.Concat(planRows)
            .OrderBy(r => r.Bucket)
            .ThenBy(r => r.Bucket == PlansAndRecurringBucket.Ended ? -r.SortedAt.UtcTicks : r.SortedAt.UtcTicks)
            .ThenBy(r => r.Description, StringComparer.CurrentCulture)
            .ThenBy(r => r.Id)
            .ToList();
    }
}
