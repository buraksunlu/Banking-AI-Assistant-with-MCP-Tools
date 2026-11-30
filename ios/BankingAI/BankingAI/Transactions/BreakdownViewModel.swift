import Foundation
import Observation

/// A group of one currency's breakdown, the unit a page belongs to (IOS-14).
struct BreakdownGroupKey: Hashable {
    enum Group: Hashable { case routine, nonRoutine }
    let currency: String
    let group: Group
}

/// The breakdown behind a chat answer's spending link (DEMO-02): the backend's two groups per currency. A period the backend does
/// not break down (`periodTooLong`) leaves the screen to the plain, paged list. Each group arrives with its first page; the rest
/// comes a page at a time as the reader reaches the group's end (IOS-14), and the figures above it stay the backend's whole-group
/// totals and counts.
@Observable
final class BreakdownViewModel {
    typealias State = ListState<CurrencyBreakdown>
    private let loader = ListLoader<CurrencyBreakdown>()
    var state: State { loader.state }
    var refreshError: String? { loader.refreshError }
    /// True once the backend answered that the period is too long to break down.
    private(set) var showsPlainList = false
    /// "5 Eylül 2026" or "1 Ekim 2026 – 31 Ekim 2026", the days the backend resolved.
    private(set) var periodText: String?
    /// The rows after each group's first page, by currency.
    private(set) var moreRoutine: [String: [RoutineItem]] = [:]
    private(set) var moreNonRoutine: [String: [NonRoutineItem]] = [:]
    /// A group's failed page; its rows stay and the same page can be asked again.
    private(set) var pageErrors: [BreakdownGroupKey: String] = [:]
    /// The cursor of each group's next page; none once a group is complete.
    private(set) var cursors: [BreakdownGroupKey: String] = [:]
    @ObservationIgnored private var loadingPages: Set<BreakdownGroupKey> = []
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private let api: APIClient
    @ObservationIgnored private let filter: TransactionFilter
    @ObservationIgnored private let criteria: TransactionCriteria

    init(api: APIClient, filter: TransactionFilter, criteria: TransactionCriteria) {
        self.api = api
        self.filter = filter
        self.criteria = criteria
    }

    /// Loads, retries or refreshes; a failed refresh keeps what is shown. A new answer starts every group at its first page again.
    func load() async {
        await loader.load {
            let answer = try await self.api.send(.breakdown(filter: self.filter, criteria: self.criteria))
            self.showsPlainList = answer.periodTooLong
            let (start, end) = (answer.period.startDate, answer.period.endDate)
            self.periodText = start == end ? TransactionDisplay.date(start)
                : "\(TransactionDisplay.date(start)) – \(TransactionDisplay.date(end))"
            self.startPaging(answer.currencies)
            return answer.currencies
        }
    }

    /// The group's rows so far: its first page and every page after it.
    func routineRows(_ currency: CurrencyBreakdown) -> [RoutineItem] {
        currency.routine.items + moreRoutine[currency.currencyCode, default: []]
    }

    func nonRoutineRows(_ currency: CurrencyBreakdown) -> [NonRoutineItem] {
        currency.nonRoutine.items + moreNonRoutine[currency.currencyCode, default: []]
    }

    /// True while the group has rows the screen has not asked for yet.
    func hasMore(_ key: BreakdownGroupKey) -> Bool { cursors[key] != nil }

    /// Asks for the group's next page once at a time; a page of an answer that has since been refreshed is dropped.
    func loadMore(_ key: BreakdownGroupKey) async {
        guard let cursor = cursors[key], !loadingPages.contains(key) else { return }
        let ticket = generation
        loadingPages.insert(key)
        pageErrors[key] = nil
        defer { if ticket == generation { loadingPages.remove(key) } }
        do {
            switch key.group {
            case .routine:
                let page = try await api.send(.routinePage(filter: filter, criteria: criteria, currency: key.currency, cursor: cursor))
                guard ticket == generation else { return }
                moreRoutine[key.currency, default: []] += page.items
                cursors[key] = page.nextCursor
            case .nonRoutine:
                let page = try await api.send(.nonRoutinePage(filter: filter, criteria: criteria, currency: key.currency, cursor: cursor))
                guard ticket == generation else { return }
                moreNonRoutine[key.currency, default: []] += page.items
                cursors[key] = page.nextCursor
            }
        } catch {
            guard ticket == generation else { return }
            let failure = error as? APIError ?? .invalidResponse(status: 0)
            if !failure.isSilent { pageErrors[key] = failure.message }
        }
    }

    private func startPaging(_ currencies: [CurrencyBreakdown]) {
        generation += 1
        loadingPages = []
        moreRoutine = [:]
        moreNonRoutine = [:]
        pageErrors = [:]
        var next: [BreakdownGroupKey: String] = [:]
        for currency in currencies {
            next[BreakdownGroupKey(currency: currency.currencyCode, group: .routine)] = currency.routine.nextCursor
            next[BreakdownGroupKey(currency: currency.currencyCode, group: .nonRoutine)] = currency.nonRoutine.nextCursor
        }
        cursors = next
    }
}

/// One transaction's place in the breakdown, for its detail screen (DEMO-02).
@Observable
final class TransactionInsightViewModel {
    enum State: Equatable {
        case loading
        case loaded(TransactionInsight)
        case failed(String)
    }

    private(set) var state: State = .loading
    @ObservationIgnored private let api: APIClient
    @ObservationIgnored private let id: UUID

    init(api: APIClient, id: UUID) {
        self.api = api
        self.id = id
    }

    /// Loads or retries; cancellation and an expired session show nothing.
    func load() async {
        if case .failed = state { state = .loading }
        do {
            state = .loaded(try await api.send(.insight(id: id)))
        } catch let error as APIError {
            if !error.isSilent { state = .failed(error.message) }
        } catch {
            state = .failed(APIError.invalidResponse(status: 0).message)
        }
    }
}
