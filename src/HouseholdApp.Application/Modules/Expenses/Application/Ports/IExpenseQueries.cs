using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public sealed record ExpenseListParticipantDto(Guid UserId, string DisplayName, long Cents, string? PictureUrl);

public sealed record ExpenseListItem(
    Guid Id,
    string Description,
    DateTimeOffset Date,
    long TotalCents,
    IReadOnlyList<ExpenseListParticipantDto> FundingSources,
    IReadOnlyList<ExpenseListParticipantDto> Allocations,
    string? GroupName,
    DateTimeOffset? RecordedAt = null,
    string? GroupIcon = null,
    InstallmentLink? Installment = null,
    InstallmentPlanSummary? Plan = null,
    bool IsVoided = false,
    bool IsCorrection = false,
    ExpenseCategoryDto? Category = null);

public enum InstallmentSlotStatus { Created, Voided, Upcoming, NotCreated }

public sealed record InstallmentSlot(int Number, DateOnly DueDate, long Cents, InstallmentSlotStatus Status);

/// <summary>Every installment of a plan with its status; Created/Remaining are the cents created and still to come.</summary>
public sealed record InstallmentPlanSummary(
    Guid PlanId, string Description, int Count, InstallmentPlanStatus Status,
    IReadOnlyList<InstallmentSlot> Slots, long CreatedCents, long RemainingCents, long DownPaymentCents = 0);

public sealed record InstallmentPlanPage(
    InstallmentPlanSummary Summary, Guid HouseholdId, Guid ExpenseGroupId, string GroupName, string GroupIcon,
    Guid PayerId, string PayerName, long TotalCents, DateOnly PurchaseDate, DateOnly FirstDate,
    IReadOnlyList<ExpenseListParticipantDto> SplitPerInstallment, long ViewerShareCents,
    int NextNumber, long? PayoffCents,
    IReadOnlyList<ExpenseListParticipantDto> RemainingShares,
    long DownPaymentCents = 0,
    Guid? CategoryId = null);

public sealed record RecurringExpensePage(
    Guid Id, Guid HouseholdId, string Description, RecurrenceSchedule Schedule, RecurringExpenseStatus Status,
    DateTimeOffset NextOccurrenceAt, Guid ExpenseGroupId, string GroupName, string GroupIcon,
    Guid PayerId, string PayerName, long TotalCents,
    IReadOnlyList<ExpenseListParticipantDto> Split, long ViewerShareCents,
    IReadOnlyList<ExpenseListItem> Expenses,
    Guid? CategoryId = null);

public enum UpcomingSource { Installment, Recurring }

/// <summary>One plan or template in the window; repeats from the same source fold into Occurrences (x N).</summary>
public sealed record UpcomingItem(
    UpcomingSource Source, Guid SourceId, string Description, Guid GroupId, DateOnly FirstDate, int Occurrences,
    int? Number, int? Count, RecurrenceFrequency? Frequency, Guid PayerId, long TotalCents, long ViewerShareCents,
    string? GroupName = null, string? GroupIcon = null, string? PayerName = null);

public sealed record UpcomingSummary(IReadOnlyList<UpcomingItem> Items, long TotalCents, long ViewerShareCents)
{
    public static UpcomingSummary Empty { get; } = new([], 0, 0);
}

/// <summary>Template data Upcoming needs (amount, split and the schedule that fires it).</summary>
public sealed record RecurringTemplate(
    Guid Id, string Description, Guid GroupId, RecurrenceSchedule Schedule,
    IReadOnlyList<FundingSource> FundingSources, IReadOnlyList<Allocation> Allocations);

public enum PaymentPerspective { ViewerPaid, ViewerReceived, Others }

/// <summary>A recorded payment between two members. Payer/Recipient Cents carry the payment amount.</summary>
public sealed record SettlementListItem(
    Guid Id,
    DateTimeOffset Date,
    ExpenseListParticipantDto Payer,
    ExpenseListParticipantDto Recipient,
    long Cents,
    string? GroupName,
    bool IsHouseholdSettle = false,
    bool IsOffset = false)
{
    public PaymentPerspective PerspectiveFor(Guid viewerId) =>
        Payer.UserId == viewerId ? PaymentPerspective.ViewerPaid
        : Recipient.UserId == viewerId ? PaymentPerspective.ViewerReceived
        : PaymentPerspective.Others;
}

public sealed record GroupCard(
    Guid Id, string Name, IReadOnlyList<MemberBalance> Balances,
    string? LastExpenseDescription, DateTimeOffset? LastExpenseDate, string Icon = GroupIcons.Default);

/// <summary>
/// Expenses/Settlements hold the Recent timeline only (after the last settled-up marker, or the latest 30 without
/// one). <see cref="HasOlder"/> says more exist; <see cref="FirstOlderCursor"/> starts the Older paging where Recent
/// ended (null when the settled-up marker alone defines Older).
/// </summary>
public sealed record ExpensesHome(
    IReadOnlyList<MemberBalance> Balances, IReadOnlyList<GroupCard> Groups,
    IReadOnlyList<ExpenseListItem> Expenses, IReadOnlyList<SettlementListItem> Settlements,
    bool HasOlder = false, string? FirstOlderCursor = null);

public sealed record GroupPage(
    Guid Id, string Name, IReadOnlyList<MemberBalance> Balances,
    IReadOnlyList<ExpenseListItem> Expenses, IReadOnlyList<SettlementListItem> Settlements,
    bool HasOlder = false, string? FirstOlderCursor = null, string Icon = GroupIcons.Default);

public sealed record TimelinePage(
    IReadOnlyList<ExpenseListItem> Expenses, IReadOnlyList<SettlementListItem> Settlements, string? NextCursor);

public sealed record SettlementPreviewLeg(
    Guid GroupId, string GroupName, long Cents, bool IsOffset, string GroupIcon = GroupIcons.Default);

public sealed record SettlementPreview(
    IReadOnlyList<SettlementPreviewLeg> Legs, long OwedCents, SettlementSplitError? Error);

public sealed record ExpenseDetail(
    Guid Id, Guid HouseholdId, Guid ExpenseGroupId, string Description, DateTimeOffset Date,
    long TotalCents, bool IsVoided, string? VoidReason,
    IReadOnlyList<FundingSourceDto> FundingSources,
    IReadOnlyList<AllocationDto> Allocations,
    DateTimeOffset RecordedAt,
    InstallmentLink? Installment = null,
    Guid? RecurringExpenseId = null,
    Guid? CategoryId = null);

public sealed record ExpenseSheet(ExpenseListItem Expense, Guid GroupId, Guid? RecurringExpenseId);

/// <summary>
/// Balance between the viewer and one other member. Positive Cents: the member owes the viewer;
/// negative: the viewer owes the member. IsFormerMember marks someone who left or was removed but still
/// has a settleable balance (ADR 0015).
/// </summary>
public sealed record MemberBalance(Guid UserId, string DisplayName, long Cents, string? PictureUrl, bool IsFormerMember = false);

public sealed record ExpenseGroupSummary(Guid Id, string Name, string? Description, string Icon = GroupIcons.Default);

public enum PlansAndRecurringKind { Recurring, Plan }

/// <summary>Active rows first (soonest next date), then paused templates, then ended templates and finished plans.</summary>
public enum PlansAndRecurringBucket { Active = 0, Paused = 1, Ended = 2 }

/// <summary>
/// One row of the "Plans &amp; recurring" list. Recurring rows carry Schedule/RecurringStatus; plan rows carry
/// PlanStatus/Count/CreatedCount. NextDate is null for paused and ended rows.
/// </summary>
public sealed record PlansAndRecurringRow(
    PlansAndRecurringKind Kind, Guid Id, string Description, Guid GroupId, string GroupName, string GroupIcon,
    long AmountCents, PlansAndRecurringBucket Bucket, DateOnly? NextDate, DateTimeOffset SortedAt,
    RecurrenceSchedule? Schedule = null, RecurringExpenseStatus? RecurringStatus = null,
    InstallmentPlanStatus? PlanStatus = null, int? Count = null, int? CreatedCount = null);

public interface IExpenseQueries
{
    /// <summary>Viewer-relative total and per-group balances over non-deleted groups; see <see cref="MemberBalance"/>.</summary>
    Task<ExpensesHome> GetExpensesHomeAsync(Guid householdId, Guid viewerId, CancellationToken ct = default);

    /// <summary>Null when the group is missing, belongs to another household, or is deleted.</summary>
    Task<GroupPage?> GetGroupPageAsync(Guid householdId, Guid groupId, Guid viewerId, CancellationToken ct = default);

    /// <summary>
    /// One keyset page of entries older than the Recent timeline of a group (or of the home when
    /// <paramref name="groupId"/> is null). A null <paramref name="cursor"/> starts where the settled-up marker ends Recent.
    /// </summary>
    Task<TimelinePage> GetOlderTimelineAsync(
        Guid householdId, Guid? groupId, string? cursor, int pageSize = 30, CancellationToken ct = default);

    /// <summary>Viewer-relative balances over non-deleted groups, or one group when <paramref name="groupId"/> is set.</summary>
    Task<IReadOnlyList<MemberBalance>> GetBalancesAsync(
        Guid householdId, Guid viewerId, Guid? groupId = null, CancellationToken ct = default);

    Task<SettlementPreview> PreviewHouseholdSettlementAsync(
        Guid householdId, Guid payerId, Guid recipientId, long cents, CancellationToken ct = default);

    Task<ExpenseDetail?> GetExpenseAsync(Guid expenseId, CancellationToken ct = default);

    /// <summary>One expense with names for the activity sheet; null when missing, in another household, or in a deleted group.</summary>
    Task<ExpenseSheet?> GetExpenseSheetAsync(Guid householdId, Guid expenseId, CancellationToken ct = default);

    Task<IReadOnlyList<ExpenseGroupSummary>> ListExpenseGroupsAsync(
        Guid householdId, CancellationToken ct = default);

    /// <summary>Recurring templates and installment plans of non-deleted groups, in <see cref="PlansAndRecurringBucket"/> order.</summary>
    Task<IReadOnlyList<PlansAndRecurringRow>> ListPlansAndRecurringAsync(
        Guid householdId, CancellationToken ct = default);

    /// <summary>Active recurring expenses and installment plans of one group, for the delete confirmation.</summary>
    Task<GroupScheduleCounts> GetGroupScheduleCountsAsync(Guid householdId, Guid groupId, CancellationToken ct = default);

    /// <summary>Null when the plan is missing, belongs to another household, or its group is deleted.</summary>
    Task<InstallmentPlanPage?> GetInstallmentPlanPageAsync(
        Guid householdId, Guid planId, Guid viewerId, CancellationToken ct = default);

    /// <summary>Null when the template is missing, belongs to another household, or its group is deleted.</summary>
    Task<RecurringExpensePage?> GetRecurringExpensePageAsync(
        Guid householdId, Guid recurringExpenseId, Guid viewerId, CancellationToken ct = default);

    /// <summary>Plan installments and recurring templates due in the next 30 days; one group when <paramref name="groupId"/> is set.</summary>
    Task<UpcomingSummary> GetUpcomingAsync(
        Guid householdId, Guid? groupId, Guid viewerId, CancellationToken ct = default);

    /// <summary>The category of the latest non-voided expense with the same description, unless since archived.</summary>
    Task<Guid?> SuggestCategoryAsync(Guid householdId, string description, CancellationToken ct = default);

    /// <summary>Most frequent descriptions first; one group when <paramref name="groupId"/> is set.</summary>
    Task<IReadOnlyList<UncategorizedRow>> ListUncategorizedAsync(
        Guid householdId, Guid? groupId = null, CancellationToken ct = default);

    Task<int> CountUncategorizedAsync(Guid householdId, CancellationToken ct = default);
}

public sealed record GroupScheduleCounts(int ActiveRecurring, int ActivePlans);

/// <summary>
/// Uncategorized, non-voided expenses of non-deleted groups that share a description (compared by
/// <see cref="DescriptionKey"/>), for categorizing them in one pick. Description is the most recent spelling.
/// </summary>
public sealed record UncategorizedRow(
    string Key, string Description, int Count, long TotalCents, DateTimeOffset FirstDate, DateTimeOffset LastDate,
    IReadOnlyList<UncategorizedExpense> Expenses);

public sealed record UncategorizedExpense(Guid Id, string Description, DateTimeOffset Date, long TotalCents, string GroupIcon);
