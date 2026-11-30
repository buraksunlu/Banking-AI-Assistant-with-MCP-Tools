#if DEBUG
import Foundation

/// The presentation's other way (DEMO-05 PR4): the chat's events and the tab shown go to the presentation's server on this Mac,
/// so the stage follows what really happened on the phone. Debug builds only, like DemoLink. Each body holds exactly the
/// fields the server accepts (presentation/server.py `EVENT_FIELDS`); there is no key for the question, the answer or a figure.
/// Sent and forgotten: with the server down the event is lost and the chat never waits for it.
enum DemoEvents {
    static let endpoint = URL(string: "http://127.0.0.1:7300/api/event")!

    /// The server's limits; a number past them would get the whole event refused.
    private static let maxMs = 120_000
    private static let maxCards = 20
    private static let maxTools = 3

    private struct Body: Encodable {
        let type: String
        var reply: String?
        var ms: Int?
        var cards: Int?
        var tools: [String]?
        var code: String?
        var tab: String?
    }

    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 1
        configuration.waitsForConnectivity = false
        return URLSession(configuration: configuration)
    }()

    static func body(for event: ChatEvent) -> Data {
        switch event {
        case .sent:
            encode(Body(type: "sent"))
        case .answered(let reply, let ms, let cards, let tools):
            encode(Body(type: "answered", reply: name(of: reply), ms: min(ms, maxMs), cards: min(cards, maxCards),
                        tools: Array(tools.prefix(maxTools))))
        case .failed(let ms, let code):
            encode(Body(type: "failed", ms: min(ms, maxMs), code: code))
        case .stopped(let ms):
            encode(Body(type: "stopped", ms: min(ms, maxMs)))
        }
    }

    static func body(for tab: AppTab) -> Data {
        encode(Body(type: "tab", tab: DemoLink.name(of: tab)))
    }

    static func post(_ event: ChatEvent) {
        post(body(for: event))
    }

    static func post(_ tab: AppTab) {
        post(body(for: tab))
    }

    private static func post(_ body: Data) {
        var request = URLRequest(url: endpoint)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = body
        session.dataTask(with: request).resume()
    }

    private static func name(of reply: AssistantReplyType) -> String {
        switch reply {
        case .answer: "answer"
        case .clarification: "clarification"
        case .outOfScope: "outOfScope"
        }
    }

    private static func encode(_ body: Body) -> Data {
        // Only strings, integers and a string list: encoding cannot fail.
        (try? JSONEncoder().encode(body)) ?? Data()
    }
}
#endif
