import Foundation
import Observation

/// What happened to one message, for whoever watches the chat (DEMO-05 PR4, K1-A): only the kind of reply, how long it took,
/// how many cards and the names of the tools that ran. Never the question, the answer or a figure (K2-B).
enum ChatEvent: Equatable {
    case sent
    case answered(reply: AssistantReplyType, ms: Int, cards: Int, tools: [String])
    /// The API's machine code (API-13), or one of the app's own for an error with no problem body.
    case failed(ms: Int, code: String)
    case stopped(ms: Int)
}

/// The chat screen's whole state and its actions (AI-08). The screen only shows it; every rule lives here, so it is tested
/// without a screen.
@Observable
final class ChatViewModel {
    /// Shown in an empty chat when the starter questions cannot be had (decision AI-08 K9-A, CHAT-06 K4-B). The same three the
    /// out-of-scope reply offers: every customer gets an answer to them (CHAT-06 K5-A).
    static let examples = ["Bu ay ne kadar harcadım?", "Geçen ay en çok hangi kategoriye harcadım?", "Geçen ay toplam ne kadar harcadım?"]

    /// The API's limit for one message (AssistantMessageRequest), counted the same way.
    static let maxLength = 500

    var draft = ""
    private(set) var messages: [ChatMessage] = []
    private(set) var isWaiting = false
    /// nil until the status is known; false shows the banner and closes the input.
    private(set) var isAvailable: Bool?
    /// The questions offered under the last answer (CHAT-06 K1-B); emptied as soon as anything is sent, because the server
    /// recognises its offer in the next message only.
    private(set) var suggestions: [String] = []
    /// The options of the question just asked back (CHAT-10 PR3), one tappable row each; emptied like the suggestions as soon
    /// as anything is sent, because the server waits for an answer to its last question only (K8-A, D1-A).
    private(set) var choices: [AssistantChoice] = []
    /// The row under the options that invites an answer of the user's own (PR3b D6-A); it goes with them.
    private(set) var inputHint = ""
    /// The questions of an empty chat; empty while they are still being asked for.
    private(set) var starters: [String] = []
    /// The profile's Basit/Detaylı default (UX-01 PR5); shared with the profile screen.
    @ObservationIgnored private let api: APIClient
    @ObservationIgnored private var pending: Task<Void, Never>?
    @ObservationIgnored private let now: () -> ContinuousClock.Instant
    /// Told about every message; nil unless a debug build's presentation link sets it (App/MainTabView, DEMO-05 PR4).
    @ObservationIgnored var onEvent: ((ChatEvent) -> Void)?

    init(api: APIClient, now: @escaping () -> ContinuousClock.Instant = { ContinuousClock.now }) {
        self.api = api
        self.now = now
    }

    /// One message at a time: the single local model answers in turn, and the API allows ten a minute (SEC-06).
    var canSend: Bool { isAvailable != false && !isWaiting }

    /// The draft's length as the API counts it (Unicode characters, not Swift's grapheme clusters); the screen's counter
    /// shows the same number the limit checks (UI-02 K5-C).
    var draftLength: Int { Self.trimmed(draft).unicodeScalars.count }

    var canSendDraft: Bool {
        canSend && draftLength > 0 && draftLength <= Self.maxLength
    }

    var unavailableMessage: String? {
        isAvailable == false ? "\(Brand.assistantName) şu an kullanılamıyor." : nil
    }

    /// Asks whether the assistant can answer (decision AI-08 K7-A). A failed check leaves the state as it was.
    func checkStatus() async {
        if let status = try? await api.send(.assistantStatus) {
            isAvailable = status.available
        }
    }

    /// What the screen asks for when it opens: the status and, for an empty chat only, the starters, side by side (CHAT-06 K3-B).
    func open() async {
        async let status: Void = checkStatus()
        if messages.isEmpty {
            await loadStarters()
        }
        await status
    }

    /// The starter questions; the fixed examples when there are none (K4-B). Never touches the banner: only the status does.
    private func loadStarters() async {
        let loaded = (try? await api.send(.assistantSuggestions))?.suggestions ?? []
        starters = loaded.isEmpty ? Self.examples : loaded
    }

    func sendDraft() async {
        guard canSendDraft else { return }
        let text = Self.trimmed(draft)
        draft = ""
        await send(text)
    }

    func send(_ text: String) async {
        let text = Self.trimmed(text)
        guard canSend, !text.isEmpty else { return }
        let message = ChatMessage(role: .user, text: text, state: .waiting)
        messages.append(message)
        await ask(message.id)
    }

    /// Sends a failed or stopped message again, in its own balloon (no second copy of the question).
    func retry(_ id: UUID) async {
        guard canSend, let index = messages.firstIndex(where: { $0.id == id }), messages[index].role == .user else { return }
        messages[index].state = .waiting
        await ask(id)
    }

    /// Stops waiting: the request is cancelled and the message is marked stopped, not failed (decision AI-08 K5-C).
    func stop() {
        pending?.cancel()
    }

    private func ask(_ id: UUID) async {
        guard let text = messages.first(where: { $0.id == id })?.text else { return }
        isWaiting = true
        suggestions = []
        choices = []
        inputHint = ""
        onEvent?(.sent)
        let started = now()
        // A task of its own, so stop() can cancel exactly this request.
        let task = Task { [api] in
            do {
                let reply = try await api.send(.assistantMessage(text))
                self.onEvent?(.answered(reply: reply.type, ms: self.milliseconds(since: started), cards: reply.cards.count,
                                        tools: reply.tools))
                self.received(reply, for: id)
            } catch let error as APIError {
                self.report(error, since: started)
                self.failed(error, for: id)
            } catch {
                self.report(.invalidResponse(status: 0), since: started)
                self.failed(.invalidResponse(status: 0), for: id)
            }
        }
        pending = task
        await task.value
        pending = nil
        isWaiting = false
    }

    private func received(_ reply: AssistantReply, for id: UUID) {
        setState(.sent, for: id)
        messages.append(ChatMessage(role: .assistant, text: reply.answer, links: reply.links, cards: reply.cards))
        choices = reply.choices
        inputHint = reply.inputHint
        // A question waiting for its answer offers nothing else to ask (D4-A).
        suggestions = reply.choices.isEmpty ? reply.suggestions : []
    }

    /// Whether one card of an answer was opened with "Tümünü göster".
    func isExpanded(_ message: UUID, card: Int) -> Bool {
        messages.first(where: { $0.id == message })?.expanded.contains(card) ?? false
    }

    /// Opens or closes a card; it only shows or hides a part that is already there, so nothing is asked.
    func toggleExpanded(_ message: UUID, card: Int) {
        guard let index = messages.firstIndex(where: { $0.id == message }) else { return }
        if messages[index].expanded.contains(card) {
            messages[index].expanded.remove(card)
        } else {
            messages[index].expanded.insert(card)
        }
    }

    /// The list a link under an answer opens: the same paged search, narrowed the way the backend wrote it (CHAT-07).
    func transactions(for link: AssistantLink) -> TransactionHistoryViewModel {
        TransactionHistoryViewModel(api: api, filter: link.filter, criteria: link.criteria)
    }

    /// The breakdown of a spending link (DEMO-02): only a plain list of personal purchases, narrowed at most by category or
    /// merchant, is the backend's spending figure; transfers, incomes and amount-limited searches stay plain lists.
    func breakdown(for link: AssistantLink) -> BreakdownViewModel? {
        let criteria = link.criteria
        guard criteria.kind == .purchase, criteria.accountType == .personal, criteria.direction == nil, criteria.counterparty == nil,
              criteria.minAmount == nil, criteria.maxAmount == nil, criteria.currencyCode == nil else { return nil }
        return BreakdownViewModel(api: api, filter: link.filter, criteria: criteria)
    }

    /// The detail screen's insight of one transaction (DEMO-02).
    func insight(for item: TransactionItem) -> TransactionInsightViewModel {
        TransactionInsightViewModel(api: api, id: item.id)
    }

    private func report(_ error: APIError, since started: ContinuousClock.Instant) {
        guard let onEvent else { return }
        let ms = milliseconds(since: started)
        switch error {
        case .cancelled: onEvent(.stopped(ms: ms))
        case .problem(_, let code, _, _): onEvent(.failed(ms: ms, code: code))
        case .unreachable: onEvent(.failed(ms: ms, code: "unreachable"))
        case .invalidResponse: onEvent(.failed(ms: ms, code: "invalid_response"))
        case .validation: onEvent(.failed(ms: ms, code: "validation_failed"))
        }
    }

    private func milliseconds(since started: ContinuousClock.Instant) -> Int {
        let elapsed = (now() - started).components
        return Int(elapsed.seconds) * 1000 + Int(elapsed.attoseconds / 1_000_000_000_000_000)
    }

    private func failed(_ error: APIError, for id: UUID) {
        switch error {
        case .cancelled:
            setState(.stopped, for: id)
        case .problem(status: 503, _, _, _):
            // The assistant is down: the banner says so and the input closes until a status check says it is back.
            isAvailable = false
            setState(.failed(error.message), for: id)
        default:
            // 401 has already signed out (APIClient); the login screen replaces this one.
            setState(.failed(error.message), for: id)
        }
    }

    private func setState(_ state: ChatMessage.State, for id: UUID) {
        if let index = messages.firstIndex(where: { $0.id == id }) {
            messages[index].state = state
        }
    }

    private static func trimmed(_ text: String) -> String {
        text.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
