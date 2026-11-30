import Foundation
import Observation

/// A statement of all accounts or one account. Rows, period and cursor are committed together on success.
@Observable
final class TransactionHistoryViewModel {
    static let pageSize = 20
    private(set) var items: [TransactionItem] = []
    private(set) var filter: TransactionFilter
    private(set) var totalCount = 0
    private(set) var hasMore = true
    private(set) var isLoading = false
    private(set) var errorMessage: String?
    private(set) var filterError: String?
    private(set) var periodText: String?
    private(set) var period: SearchedPeriod?
    private(set) var isUnavailable = false
    private(set) var loadedOnce = false
    @ObservationIgnored private var nextCursor: String?
    @ObservationIgnored private let accountID: UUID?
    @ObservationIgnored private let criteria: TransactionCriteria
    @ObservationIgnored private let api: APIClient
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var pending: Task<TransactionSearchResult, Error>?
    @ObservationIgnored private var failedCursor: String?

    /// `filter` and `criteria` start the list on a chat link's search (CHAT-07); without them it is the whole history.
    init(api: APIClient, accountID: UUID? = nil, filter: TransactionFilter = .allTime, criteria: TransactionCriteria = .none) {
        self.api = api
        self.accountID = accountID
        self.filter = filter
        self.criteria = criteria
    }

    /// True only after a successful empty response, never after an initial error.
    var isEmpty: Bool { loadedOnce && items.isEmpty }

    /// Distinguishes an unused account from a period without matches.
    var emptyMessage: String {
        filter != .allTime ? "Seçilen dönemde işlem yok." :
            (accountID == nil ? "Henüz işlem yok" : "Bu hesapta henüz işlem yok.")
    }

    /// Continues only the displayed query with its own opaque cursor.
    func loadMore() async {
        guard hasMore, !isLoading, !isUnavailable else { return }
        _ = await fetch(filter, after: nextCursor, applying: false)
    }

    /// Only the first `count` rows, for a preview that never pages (a chat card's first rows, IOS-14 K3-B); the count and the
    /// period are still the whole result's.
    func loadPreview(_ count: Int) async {
        guard items.isEmpty, !isLoading, !isUnavailable else { return }
        _ = await fetch(filter, after: nil, applying: false, limit: count)
    }

    /// Refreshes the displayed filter from the first page, preserving rows on failure.
    func refresh() async {
        guard !isLoading, !isUnavailable else { return }
        _ = await fetch(filter, after: nil, applying: false)
    }

    /// Repeats the failed operation, including the first page after a failed refresh.
    func retry() async {
        guard !isLoading, !isUnavailable else { return }
        _ = await fetch(filter, after: failedCursor, applying: false)
    }

    /// Supersedes a pending page; a new selection commits only after its first page succeeds.
    func apply(_ selection: TransactionFilter) async -> Bool {
        if let message = selection.validationMessage {
            filterError = message
            return false
        }
        return await fetch(selection, after: nil, applying: true)
    }

    /// Starts a new panel draft without the previous draft's error.
    func clearFilterError() { filterError = nil }

    /// Invalidates the result even if network cancellation arrives too late.
    func cancel() {
        generation += 1
        pending?.cancel()
        pending = nil
        isLoading = false
    }

    private func fetch(_ selection: TransactionFilter, after cursor: String?, applying: Bool,
                       limit: Int? = nil) async -> Bool {
        generation += 1
        let ticket = generation
        pending?.cancel()
        isLoading = true
        if applying { filterError = nil }
        else { errorMessage = nil }
        let request = APIRequest<TransactionSearchResult>.history(accountID: accountID, filter: selection, criteria: criteria,
                                                                  limit: limit ?? Self.pageSize, cursor: cursor)
        let task = Task { try await api.send(request) }
        pending = task
        defer {
            if ticket == generation {
                isLoading = false
                pending = nil
            }
        }
        do {
            let page = try await withTaskCancellationHandler {
                try await task.value
            } onCancel: {
                task.cancel()
            }
            guard ticket == generation, !Task.isCancelled else { return false }
            items = (cursor == nil ? [] : items) + page.items
            filter = selection
            nextCursor = page.nextCursor
            hasMore = page.nextCursor != nil
            totalCount = page.totalCount
            period = page.period
            periodText = "\(TransactionDisplay.date(page.period.startDate)) – \(TransactionDisplay.date(page.period.endDate))"
            errorMessage = nil
            filterError = nil
            isUnavailable = false
            loadedOnce = true
            return true
        } catch {
            guard ticket == generation, !Task.isCancelled else { return false }
            let failure = error as? APIError ?? .invalidResponse(status: 0)
            if failure.isSilent { return false }
            if case .problem(status: 404, _, _, _) = failure { isUnavailable = true }
            if applying { filterError = failure.message }
            else {
                errorMessage = failure.message
                failedCursor = cursor
            }
            return false
        }
    }
}
