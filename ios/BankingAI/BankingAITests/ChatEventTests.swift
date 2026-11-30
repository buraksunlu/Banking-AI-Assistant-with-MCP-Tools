import Foundation
import Testing
@testable import BankingAI

private let answer = #"{"type":"Answer","answer":"Dün **145,00 TL** harcadınız.","toolCalls":[{"tool":"get_spending_summary","arguments":{"period":"Yesterday"}}],"facts":[{"label":"Toplam harcama","text":"145,00 TL"}],"suggestions":[],"choices":[],"inputHint":"","links":[]}"#

private let clarification = #"{"type":"Clarification","answer":"Hangi dönemi soruyorsunuz?","toolCalls":[],"facts":[],"suggestions":[],"choices":[{"label":"Bu ay","detail":""},{"label":"Geçen ay","detail":""}],"inputHint":"Başka bir dönem yazın","links":[]}"#

/// Hands out the instants a test lines up: the first when a message goes out, the next when its answer or error comes back.
private final class Ticker {
    private var instants: [ContinuousClock.Instant]

    init(_ milliseconds: Int...) {
        let start = ContinuousClock.now
        instants = milliseconds.map { start.advanced(by: .milliseconds($0)) }
    }

    func now() -> ContinuousClock.Instant {
        instants.count > 1 ? instants.removeFirst() : instants[0]
    }
}

// DEMO-05 PR4 (K1-A): what the chat tells an observer about each message. Only the kind of reply, how long it took, how many
// cards and which tools: never the question, the answer or a figure (K2-B).
@MainActor
struct ChatEventTests {
    private func model(_ app: TestApp, _ ticker: Ticker) -> (ChatViewModel, () -> [ChatEvent]) {
        let model = ChatViewModel(api: app.api, now: ticker.now)
        var events: [ChatEvent] = []
        model.onEvent = { events.append($0) }
        return (model, { events })
    }

    private func assistant(_ message: @escaping @Sendable () throws -> MockURLProtocol.Answer) -> MockURLProtocol.Handler {
        { _ in try message() }
    }

    @Test func anAnswerSaysHowLongItTookAndWhichToolRan() async {
        let (model, events) = model(TestApp(assistant { json(200, answer) }), Ticker(0, 2140))

        await model.send("Dün ne harcadım?")

        #expect(events() == [.sent, .answered(reply: .answer, ms: 2140, cards: 0, tools: ["get_spending_summary"])])
    }

    @Test func aQuestionBackIsAnAnswerWithoutATool() async {
        let (model, events) = model(TestApp(assistant { json(200, clarification) }), Ticker(0, 900))

        await model.send("Ne harcadım?")

        #expect(events() == [.sent, .answered(reply: .clarification, ms: 900, cards: 0, tools: [])])
    }

    @Test func aFailureCarriesTheAPIsCodeOnly() async {
        let (model, events) = model(TestApp(assistant { problem(503, "assistant_unavailable", "Kılavuz şu an kullanılamıyor.") }),
                                    Ticker(0, 40))

        await model.send("Dün ne harcadım?")

        #expect(events() == [.sent, .failed(ms: 40, code: "assistant_unavailable")])
    }

    @Test func anUnreachableAPIHasACodeOfItsOwn() async {
        let (model, events) = model(TestApp(assistant { throw URLError(.cannotConnectToHost) }), Ticker(0, 5))

        await model.send("Dün ne harcadım?")

        #expect(events() == [.sent, .failed(ms: 5, code: "unreachable")])
    }

    @Test func stoppingIsNotAFailure() async throws {
        let app = TestApp(delay: 5, assistant { json(200, answer) })
        let (model, events) = model(app, Ticker(0, 1200))

        let sending = Task { await model.send("Dün ne harcadım?") }
        try await waitUntil { model.isWaiting && !app.requests.isEmpty }
        model.stop()
        await sending.value

        #expect(events() == [.sent, .stopped(ms: 1200)])
    }

    @Test func aRetryIsSentAgain() async throws {
        let app = TestApp(assistant { problem(504, "assistant_timeout", "Kılavuz zamanında cevap veremedi; tekrar deneyin.") })
        let (model, events) = model(app, Ticker(0, 30000, 30000, 30100))
        await model.send("Dün ne harcadım?")

        await model.retry(try #require(model.messages.first).id)

        #expect(events() == [.sent, .failed(ms: 30000, code: "assistant_timeout"), .sent, .failed(ms: 100, code: "assistant_timeout")])
    }

    @Test func aMessageDroppedWhileWaitingTellsNothing() async throws {
        let app = TestApp(delay: 0.5, assistant { json(200, answer) })
        let (model, events) = model(app, Ticker(0, 500))

        let sending = Task { await model.send("Dün ne harcadım?") }
        try await waitUntil { model.isWaiting }
        await model.send("Bu hafta ne harcadım?")
        await sending.value

        #expect(events().filter { $0 == .sent }.count == 1)
    }
}
