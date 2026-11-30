import Foundation

/// Body of `POST /api/auth/login`.
struct LoginRequest: Encodable {
    let username: String
    let password: String
}

/// A successful login: the bearer token and the moment the API stops accepting it (60 minutes, SEC-01b).
struct LoginResponse: Decodable, Equatable {
    let token: String
    let expiresAt: Date
}

/// `GET /api/me`: who the token belongs to. The internal customer id is deliberately not part of it.
struct MeResponse: Decodable, Equatable {
    let username: String
    let customerNumber: String
    let firstName: String
    let lastName: String
    let preferredCurrency: String
    let timeZone: String
}

/// The API's error body (ProblemDetails with `code`, API-13); only what the app uses.
struct ProblemBody: Decodable {
    let title: String?
    let status: Int?
    let code: String?
    let errors: [String: [String]]?
}

/// Body of `POST /api/assistant/messages`: only the user's text; the customer comes from the token.
struct AssistantMessageRequest: Encodable {
    let message: String
}

/// What kind of reply the assistant gave (the API writes the exact names).
enum AssistantReplyType: String, Decodable {
    case answer = "Answer"
    case clarification = "Clarification"
    case outOfScope = "OutOfScope"
}

/// Reply of `POST /api/assistant/messages`. The API also sends the tools and figures used; the app does not show them yet
/// (IOS-11, decision AI-08 K13-A), so of the tools only the names are read, for the presentation's events (DEMO-05 PR4, K2-B;
/// the arguments may hold the user's own words), and the figures not at all. `suggestions` are the questions to offer under the answer
/// (CHAT-06); required, so a reply without them is a contract mismatch rather than "none" (K6-A). `links` are the buttons
/// under the answer (CHAT-07): required as a list too, but one link this app cannot read is dropped, not the whole answer
/// (CHAT-07 K5-A), so an older app still shows what a newer API answers. `choices` are the options of a question asked back
/// (CHAT-10 PR3): required, and one broken option fails the reply, because half a choice is worse than a visible failure (D2-A).
/// `inputHint` is a last row inviting an answer of the user's own ("Başka bir tutar yazın"), "" when there is none (PR3b D6-A).
/// `cards` are the answer drawn as cards (UX-01 PR5): a card this app cannot read is dropped like a link, and a reply without the
/// field (an older API) has none, so the answer's text is shown as before.
struct AssistantReply: Decodable, Equatable {
    let type: AssistantReplyType
    let answer: String
    let suggestions: [String]
    let choices: [AssistantChoice]
    let inputHint: String
    let links: [AssistantLink]
    let cards: [AssistantCard]
    let tools: [String]

    private enum Keys: String, CodingKey { case type, answer, suggestions, choices, inputHint, links, cards, toolCalls }

    private struct ToolName: Decodable { let tool: String }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Keys.self)
        type = try values.decode(AssistantReplyType.self, forKey: .type)
        answer = try values.decode(String.self, forKey: .answer)
        suggestions = try values.decode([String].self, forKey: .suggestions)
        choices = try values.decode([AssistantChoice].self, forKey: .choices)
        inputHint = try values.decode(String.self, forKey: .inputHint)
        links = try values.decode([Skippable<AssistantLink>].self, forKey: .links).compactMap(\.value)
        cards = (try values.decodeIfPresent([Skippable<AssistantCard>].self, forKey: .cards) ?? []).compactMap(\.value)
        tools = (try values.decodeIfPresent([Skippable<ToolName>].self, forKey: .toolCalls) ?? []).compactMap(\.value?.tool)
    }
}

/// One answer card (UX-01 PR4/PR5), built by the AI service's code from the backend's result. Every text is shown as it came;
/// the figures behind them (`amount`) are not decoded, because the phone neither formats nor computes one (K3-B).
struct AssistantCard: Decodable, Equatable, Hashable {
    let title: String
    let headline: CardHeadline
    let change: CardChange?
    let simple: [CardBlock]
    let detailed: [CardBlock]
    let sentence: String
    /// Code's fixed sentences under the card (an estimate's rule, an investment warning; UX-01 PR6 K4-A); none from an older API.
    let notes: [String]

    private enum Keys: String, CodingKey { case title, headline, change, simple, detailed, sentence, notes }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Keys.self)
        title = try values.decode(String.self, forKey: .title)
        headline = try values.decode(CardHeadline.self, forKey: .headline)
        change = try values.decodeIfPresent(CardChange.self, forKey: .change)
        simple = try values.decode([CardBlock].self, forKey: .simple)
        detailed = try values.decode([CardBlock].self, forKey: .detailed)
        sentence = try values.decode(String.self, forKey: .sentence)
        notes = try values.decodeIfPresent([String].self, forKey: .notes) ?? []
    }
}

/// The card's big figure, written by the AI service; it may be a share rather than money (UX-01 PR6 K7-B), so only its text is read.
struct CardHeadline: Decodable, Equatable, Hashable {
    let text: String
}

/// Which way a figure moved; only an arrow, never a colour that judges more as bad (UX-01 PR2 rule).
enum CardDirection: String, Decodable, Hashable {
    case up, down, same
}

/// The line under the big figure: "%50,84 artış" against "Ağustos 2026" (`against`) and its amount (`againstText`).
struct CardChange: Decodable, Equatable, Hashable {
    let direction: CardDirection
    let against: String
    let againstText: String
    let text: String
}

/// A part of a card: bars (`rows`), a monthly series (`points`, the month to point out in `highlight`), label–value pairs
/// (`items`) or lines of payments and purchases (`entries`, UX-01 PR6a). A kind this app does not know fails the card, which is
/// then dropped.
struct CardBlock: Decodable, Equatable, Hashable {
    enum Kind: String, Decodable, Hashable {
        case bars, series, stats, list
    }

    let kind: Kind
    let rows: [CardBar]
    let points: [CardPoint]
    let items: [CardStat]
    let highlight: String?
    let entries: [CardEntry]

    private enum Keys: String, CodingKey { case kind, rows, points, items, highlight, entries }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Keys.self)
        kind = try values.decode(Kind.self, forKey: .kind)
        rows = try values.decode([CardBar].self, forKey: .rows)
        points = try values.decode([CardPoint].self, forKey: .points)
        items = try values.decode([CardStat].self, forKey: .items)
        highlight = try values.decodeIfPresent(String.self, forKey: .highlight)
        // An API older than UX-01 PR6a sends no entries; only a list block draws them.
        entries = try values.decodeIfPresent([CardEntry].self, forKey: .entries) ?? []
    }
}

/// A line of a list block: a payment or a purchase, its second line (`detail`) and its amount, with an optional arrow.
struct CardEntry: Decodable, Equatable, Hashable {
    let label: String
    let detail: String
    let text: String
    let direction: CardDirection?
}

/// A bar: `share` (0–1, the AI service's) is its length, for drawing only; `direction` only in a change's drivers.
struct CardBar: Decodable, Equatable, Hashable {
    let label: String
    let text: String
    let share: Double
    let direction: CardDirection?
    /// A smaller second line under the amount ("gelirin %60,31"; simulator trial 17 Nov 2026); empty from an older API.
    let detail: String

    private enum Keys: String, CodingKey { case label, text, share, direction, detail }

    init(label: String, text: String, share: Double, direction: CardDirection?, detail: String = "") {
        self.label = label
        self.text = text
        self.share = share
        self.direction = direction
        self.detail = detail
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Keys.self)
        label = try values.decode(String.self, forKey: .label)
        text = try values.decode(String.self, forKey: .text)
        share = try values.decode(Double.self, forKey: .share)
        direction = try values.decodeIfPresent(CardDirection.self, forKey: .direction)
        detail = try values.decodeIfPresent(String.self, forKey: .detail) ?? ""
    }
}

/// A month of a series; `partial` is the running month, drawn apart from the whole ones.
struct CardPoint: Decodable, Equatable, Hashable {
    let label: String
    let text: String
    let share: Double
    let partial: Bool
}

struct CardStat: Decodable, Equatable, Hashable {
    let label: String
    let text: String
}

/// One option of a question asked back (CHAT-10 PR3): `label` is what a tap sends, exactly as written (P4-A); `detail` says what
/// the option means, and is empty for all but the two-calculation choices (P5-A).
struct AssistantChoice: Decodable, Equatable, Hashable {
    let label: String
    let detail: String
}

/// An element that may fail to decode without failing the list around it.
private struct Skippable<Value: Decodable>: Decodable {
    let value: Value?

    init(from decoder: Decoder) throws {
        value = try? Value(from: decoder)
    }
}

/// The period a chat link names: the API's period names, `custom` carrying two days (docs/api.md, CHAT-07).
enum LinkPeriod: String, Decodable {
    case today = "Today", yesterday = "Yesterday", thisWeek = "ThisWeek", lastWeek = "LastWeek"
    case last7Days = "Last7Days", last30Days = "Last30Days", thisMonth = "ThisMonth", lastMonth = "LastMonth"
    case last3Months = "Last3Months", last6Months = "Last6Months", thisYear = "ThisYear", custom = "Custom"
}

/// The transaction search a link opens, as the backend wrote it.
struct LinkQuery: Decodable, Hashable {
    let period: LinkPeriod
    let from: String?
    let to: String?
    let kind: TransactionKind
    let accountType: AccountType
    let categoryCode: String?
    let merchant: String?
    /// ACC-01b PR2: a transfer's direction and person, a search's amount limit and its currency; null (or absent, an older
    /// backend) when the answer's tool took none. The phone passes them on as they are.
    let direction: TransactionDirection?
    let counterparty: String?
    let minAmount: Decimal?
    let maxAmount: Decimal?
    let currencyCode: String?

    /// The filter the search runs with; nil when the days do not fit the period (a range needs two real days, a named
    /// period takes none), so a link the phone would misread is never followed.
    var filter: TransactionFilter? {
        if period == .custom {
            guard let from, let to, TransactionFilter.date(from) != nil, TransactionFilter.date(to) != nil else { return nil }
            return .custom(from: from, to: to)
        }
        guard from == nil, to == nil else { return nil }
        return switch period {
        case .today: .today
        case .yesterday: .yesterday
        case .thisWeek: .thisWeek
        case .lastWeek: .lastWeek
        case .last7Days: .last7Days
        case .last30Days: .last30Days
        case .thisMonth: .thisMonth
        case .lastMonth: .lastMonth
        case .last3Months: .last3Months
        case .last6Months: .last6Months
        case .thisYear: .thisYear
        case .custom: nil
        }
    }
}

/// A button under a chat answer: the title and the list it opens (CHAT-07). Built by the backend from the answer's checked
/// tool call; the phone only asks the search the link names.
struct AssistantLink: Decodable, Hashable {
    let title: String
    let query: LinkQuery
    /// `query`'s period as the filter the list runs with, checked once when the link is read.
    let filter: TransactionFilter

    private enum Keys: String, CodingKey { case title, query }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: Keys.self)
        title = try values.decode(String.self, forKey: .title)
        query = try values.decode(LinkQuery.self, forKey: .query)
        guard let filter = query.filter else {
            throw DecodingError.dataCorruptedError(forKey: .query, in: values, debugDescription: "The period and its days do not fit.")
        }
        self.filter = filter
    }
}

/// Reply of `GET /api/assistant/suggestions`: the questions to show when the chat opens (CHAT-06).
struct AssistantSuggestions: Decodable, Equatable {
    let suggestions: [String]
}

/// Reply of `GET /api/assistant/status`: whether the chat can take questions right now.
struct AssistantStatus: Decodable, Equatable {
    let available: Bool
}

/// Whether an account is the customer's own or their shop's (the API writes the exact names).
enum AccountType: String, Decodable {
    case personal = "Personal"
    case business = "Business"
}

/// One item of `GET /api/accounts`. `createdAt` is not decoded: the screen does not show it, the order already comes from
/// the API, and its microseconds are more than `.iso8601` accepts on older systems.
struct Account: Decodable, Equatable, Identifiable {
    let id: UUID
    let accountName: String
    let accountNumber: String
    let currencyCode: String
    let accountType: AccountType
    let balance: Decimal
}

/// What a transaction is economically (the API writes the exact names). Spending is `purchase` only.
enum TransactionKind: String, Decodable {
    case purchase = "Purchase"
    case sale = "Sale"
    case transfer = "Transfer"
    case salary = "Salary"
    case openingFunding = "OpeningFunding"
}

/// Which way the money went for this account.
enum TransactionDirection: String, Decodable {
    case debit = "Debit"
    case credit = "Credit"
}

/// One transaction as every list of the API returns it (`TransactionItem`, docs/api.md). The rows show the backend's
/// `localDate`, the day in the customer's own time zone (decision IOS-07 K5-A); `occurredAtUtc` is kept as text and only the
/// detail screen turns it into a local time (IOS-06), because the API writes microseconds older iOS date parsers reject.
struct TransactionItem: Decodable, Equatable, Hashable, Identifiable {
    let id: UUID
    let accountName: String
    let occurredAtUtc: String
    /// The local day as the API writes it, "2026-10-08".
    let localDate: String
    let kind: TransactionKind
    let direction: TransactionDirection
    let amount: Decimal
    let currencyCode: String
    let merchant: String?
    let categoryCode: String?
    let categoryDisplayName: String?
    let rawDescription: String
    /// Masked ("Ege Y***"), or the account's name for an own account or a shop.
    let counterparty: String?
    let counterpartyIsOwnAccount: Bool
}

/// The days a search covered, as local dates; without a period the API searches the last three months, with `AllTime` from
/// the day of the oldest transaction.
struct SearchedPeriod: Decodable, Equatable {
    let startDate: String
    let endDate: String
}

/// Reply of `GET /api/transactions`: one page of the customer's transactions, newest first.
struct TransactionSearchResult: Decodable, Equatable {
    let period: SearchedPeriod
    let totalCount: Int
    let hasMore: Bool
    /// Asks for the page after this one; nil on the last page (API-17).
    let nextCursor: String?
    let items: [TransactionItem]
}

/// The named periods the analytics screens offer (IOS-08 K4-B). The API resolves each name with its business clock, so the
/// phone never works out a date; `AllTime` is not here because the analytics endpoints refuse it.
enum AnalyticsPeriod: String, CaseIterable, Identifiable {
    case thisMonth = "ThisMonth", lastMonth = "LastMonth", last3Months = "Last3Months", thisYear = "ThisYear"

    var id: String { rawValue }

    var title: String {
        switch self {
        case .thisMonth: "Bu ay"
        case .lastMonth: "Geçen ay"
        case .last3Months: "Son 3 ay"
        case .thisYear: "Bu yıl"
        }
    }
}

/// `GET /api/analytics/category-breakdown`: one block per currency, never added together. The `period` object of the answer
/// is not decoded; the screen already knows which period it asked for.
struct CategoryBreakdown: Decodable, Equatable {
    let currencies: [CurrencyCategoryBreakdown]
}

/// One currency's spending split by category, biggest first (the API's order).
struct CurrencyCategoryBreakdown: Decodable, Equatable, Identifiable {
    let currencyCode: String
    let totalAmount: Decimal
    let categories: [CategorySpending]

    var id: String { currencyCode }
}

/// One slice. `categoryCode == nil` is the unclassified group, which is not "Diğer" (`OTHER`). `percentage` is the backend's.
struct CategorySpending: Decodable, Equatable, Identifiable {
    let categoryCode: String?
    let displayName: String
    let amount: Decimal
    let transactionCount: Int
    let percentage: Decimal

    var id: String { categoryCode ?? AnalyticsDisplay.uncategorizedID }
}

/// `GET /api/analytics/period-comparison`: two periods' spending per currency, never added together. Only what the home
/// panel shows is decoded (UX-01 PR2); `current.endDate` is the backend's today, which the header writes.
struct PeriodComparison: Decodable, Equatable {
    let current: SearchedPeriod
    let previous: SearchedPeriod
    let currencies: [CurrencyComparison]
}

/// One currency of a comparison. `change` is current − previous as the backend computed it; `percentageChange` is nil when
/// the previous period had nothing (no rate of growth from zero).
struct CurrencyComparison: Decodable, Equatable, Identifiable {
    let currencyCode: String
    let currentAmount: Decimal
    let currentCount: Int
    let previousAmount: Decimal
    let change: Decimal
    let percentageChange: Decimal?

    var id: String { currencyCode }
}

/// `GET /api/analytics/monthly-trend`: one block per currency, never added together. The `months` list of windows and the
/// `merchantMatch` field of the answer are not decoded; the chart draws the months of each currency.
struct MonthlyTrend: Decodable, Equatable {
    let currencies: [CurrencyTrend]
}

/// One currency's months, oldest first. A month without spending is in the list with an amount of 0.
struct CurrencyTrend: Decodable, Equatable, Identifiable {
    let currencyCode: String
    let months: [MonthlySpending]

    var id: String { currencyCode }
}

/// One calendar month. `isPartial` is the month still running: its amount is not comparable with a whole month.
struct MonthlySpending: Decodable, Equatable, Identifiable {
    let year: Int
    let month: Int
    let isPartial: Bool
    let amount: Decimal
    let transactionCount: Int

    var id: String { String(format: "%04d-%02d", year, month) }
}

/// `GET /api/analytics/spending-advice` (INC-02): one complete month split into the three spending groups, at most two pieces
/// of rule-based advice per currency and, when there is none, the reason. Only what the home card shows is decoded (INC-04).
struct SpendingAdvice: Decodable, Equatable {
    let period: SearchedPeriod
    let currencies: [CurrencyAdvice]
}

/// One currency of the month. Without salary in it `incomeBase`, `spentShare` and the group shares are nil.
struct CurrencyAdvice: Decodable, Equatable, Identifiable {
    let currencyCode: String
    let totalSpent: Decimal
    let incomeBase: Decimal?
    let spentShare: Decimal?
    /// Always the three groups, in the backend's order.
    let groups: [GroupSpending]
    let advice: [AdviceItem]
    let reason: NoAdviceReason?

    var id: String { currencyCode }
}

/// The groups of INC-02 K1-B. Decoding fails on a name the app does not know, so a new group is never drawn as another one.
enum SpendingGroup: String, Decodable, CaseIterable {
    case essential = "Essential", discretionary = "Discretionary", unknown = "Unknown"
}

/// One group's spending; the share of income is nil without income.
struct GroupSpending: Decodable, Equatable {
    let group: SpendingGroup
    let amount: Decimal
    let incomeShare: Decimal?
}

/// Which INC-02 rule gave the advice.
enum AdviceRule: String, Decodable {
    case discretionaryShare = "DiscretionaryShare", categoryAboveUsual = "CategoryAboveUsual"
}

/// Why a currency has no advice.
enum NoAdviceReason: String, Decodable {
    case noIncome = "NoIncome", noRuleMatched = "NoRuleMatched"
}

/// One piece of advice. `categoryDisplayName` is nil for the share rule, which is about every discretionary category; `message`
/// is the backend's fixed Turkish template, never a model's text.
struct AdviceItem: Decodable, Equatable, Identifiable {
    let rule: AdviceRule
    let categoryCode: String?
    let categoryDisplayName: String?
    let monthlySaving: Decimal
    let annualSaving: Decimal
    let message: String

    var id: String { "\(rule.rawValue)-\(categoryCode ?? "")" }
}
