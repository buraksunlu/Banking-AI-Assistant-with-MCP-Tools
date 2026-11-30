#if DEBUG
import Foundation
import Testing
@testable import BankingAI

// DEMO-05 PR4: the body the phone posts to the presentation. Exactly the fields the presentation's server accepts
// (presentation/server.py EVENT_FIELDS), so no question, answer or figure has a key to travel under (K2-B).
@MainActor
struct DemoEventsTests {
    private func fields(_ data: Data) throws -> [String: Any] {
        try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    @Test func anAnswerIsItsKindDurationCardsAndTools() throws {
        let body = try fields(DemoEvents.body(for: .answered(reply: .answer, ms: 2140, cards: 1, tools: ["get_spending_summary"])))

        #expect(Set(body.keys) == ["type", "reply", "ms", "cards", "tools"])
        #expect(body["type"] as? String == "answered")
        #expect(body["reply"] as? String == "answer")
        #expect(body["ms"] as? Int == 2140)
        #expect(body["cards"] as? Int == 1)
        #expect(body["tools"] as? [String] == ["get_spending_summary"])
    }

    @Test(arguments: [(AssistantReplyType.answer, "answer"), (.clarification, "clarification"), (.outOfScope, "outOfScope")])
    func theReplyKindsAreTheServersNames(reply: AssistantReplyType, name: String) throws {
        let body = try fields(DemoEvents.body(for: .answered(reply: reply, ms: 1, cards: 0, tools: [])))

        #expect(body["reply"] as? String == name)
    }

    @Test func theOtherEventsCarryOnlyTheirOwnFields() throws {
        #expect(try fields(DemoEvents.body(for: .sent)) as NSDictionary == ["type": "sent"])
        #expect(try fields(DemoEvents.body(for: .failed(ms: 30500, code: "assistant_timeout"))) as NSDictionary
                == ["type": "failed", "ms": 30500, "code": "assistant_timeout"])
        #expect(try fields(DemoEvents.body(for: .stopped(ms: 1200))) as NSDictionary == ["type": "stopped", "ms": 1200])
    }

    @Test(arguments: [(AppTab.home, "home"), (.analysis, "analysis"), (.assistant, "assistant"), (.profile, "profile")])
    func aTabHasTheNameTheRemoteUses(tab: AppTab, name: String) throws {
        #expect(try fields(DemoEvents.body(for: tab)) as NSDictionary == ["type": "tab", "tab": name])
        #expect(DemoLink(url: try #require(URL(string: "compass://tab/\(name)"))) == .show(tab))
    }

    @Test func numbersStayWithinWhatTheServerAccepts() throws {
        // The server refuses an event outside its limits; the phone keeps to them so a long wait still shows on stage.
        let tools = ["get_spending_summary", "compare_spending", "get_monthly_trend", "get_income"]
        let body = try fields(DemoEvents.body(for: .answered(reply: .answer, ms: 400_000, cards: 25, tools: tools)))

        #expect(body["ms"] as? Int == 120_000)
        #expect(body["cards"] as? Int == 20)
        #expect(body["tools"] as? [String] == Array(tools.prefix(3)))
    }
}
#endif
