import Foundation
import XCTest

@available(iOS 15.0, *)
final class WorkerHostTests: XCTestCase {
    private static let bootstrap = """
        let batch = '';
        globalThis.__homlDrain = () => { const result = batch; batch = ''; return result; };
        globalThis.__homlComplete = () => {};
        """

    private struct BridgeBatch: Decodable {
        struct Request: Decodable {
            let id: Int
            let name: String
            let payload: String
        }

        struct SceneCommand: Decodable {
            let id: String
            let operation: String
            let x: Double
        }

        let apiRequest: Request?
        let requests: [SceneCommand]
    }

    @MainActor
    private func makeReadyHost() async throws -> WorkerHost {
        let bundle = Bundle(for: WorkerHostTests.self)
        let url = try XCTUnwrap(bundle.url(forResource: "homl-worker-launcher", withExtension: "html"))
        let host = WorkerHost(bundledLauncherHTML: try String(contentsOf: url, encoding: .utf8))
        try await host.waitUntilReady()
        return host
    }

    @MainActor
    func testPageWithoutLauncherInterfaceFailsReadiness() async throws {
        let host = WorkerHost(bundledLauncherHTML: "<!doctype html><title>Missing launcher</title>")
        defer { host.shutdown() }
        do {
            try await host.waitUntilReady()
            XCTFail("The launcher should fail without its JavaScript interface.")
        } catch WorkerHost.HostError.launcherInterfaceMissing {
            XCTAssertFalse(host.isReady)
        }
    }

    @MainActor
    func testHostApiResponseProducesSceneCommand() async throws {
        let host = try await makeReadyHost()
        let bundle = Bundle(for: WorkerHostTests.self)
        let url = try XCTUnwrap(bundle.url(forResource: "homl-bootstrap", withExtension: "js"))
        let bootstrap = try String(contentsOf: url, encoding: .utf8)
        let script = """
            function start() {
                homl.callApi('sample.reading', 'desk').then(
                    value => homl.setPosition('indicator', Number(value), 0, 0)
                );
            }
            """
        try await host.open(id: "bridge", bootstrap: bootstrap, scripts: [script], timeoutMilliseconds: 5_000)
        let initial = try await host.evaluate(id: "bridge", command: ["type": "start"])
        let decoder = JSONDecoder()
        let request = try XCTUnwrap(decoder.decode(BridgeBatch.self, from: Data(initial.utf8)).apiRequest)
        XCTAssertEqual(request.name, "sample.reading")
        XCTAssertEqual(request.payload, "desk")

        let response: [String: Any] = ["id": request.id, "ok": true, "value": "0.6"]
        _ = try await host.evaluate(id: "bridge", command: ["type": "complete", "reply": response])
        let update = try await host.evaluate(id: "bridge", command: ["type": "update"])
        let command = try XCTUnwrap(decoder.decode(BridgeBatch.self, from: Data(update.utf8)).requests.first)
        XCTAssertEqual(command.id, "indicator")
        XCTAssertEqual(command.operation, "position")
        XCTAssertEqual(command.x, 0.6, accuracy: 0.0001)
        try await host.close(id: "bridge")
    }

    @MainActor
    func testClassicScriptOrderAndWorkerRecovery() async throws {
        let host = try await makeReadyHost()
        let bootstrap = Self.bootstrap
        let scripts = ["const value = 'ordered';", "function start() { batch = value; }"]
        try await host.open(id: "neighbor", bootstrap: bootstrap, scripts: scripts, timeoutMilliseconds: 5_000)
        try await host.open(id: "slow", bootstrap: bootstrap, scripts: [
            """
            function update() {
                const until = performance.now() + 3000;
                while (performance.now() < until) {}
            }
            """
        ], timeoutMilliseconds: 1_000)

        do {
            _ = try await host.evaluate(id: "slow", command: ["type": "update"])
            XCTFail("The slow evaluation should have exceeded its deadline.")
        } catch {
            XCTAssertTrue(error.localizedDescription.contains("deadline") ||
                ((error as NSError).userInfo["WKJavaScriptExceptionMessage"] as? String)?.contains("deadline") == true,
                "Unexpected evaluation error: \(error)")
        }

        let neighborReply = try await host.evaluate(id: "neighbor", command: ["type": "start"])
        XCTAssertEqual(neighborReply, "ordered")
        try await host.close(id: "slow")
        try await host.open(id: "slow", bootstrap: bootstrap, scripts: scripts, timeoutMilliseconds: 5_000)
        let reopenedReply = try await host.evaluate(id: "slow", command: ["type": "start"])
        XCTAssertEqual(reopenedReply, "ordered")
        try await host.close(id: "slow")
        try await host.close(id: "neighbor")
    }

    @MainActor
    func testDocumentsMaintainIndependentScriptState() async throws {
        let host = try await makeReadyHost()
        defer { host.shutdown() }
        let script = """
            let updates = 0;
            function update() { batch = String(++updates); }
            """
        for id in ["first", "second"] {
            try await host.open(id: id, bootstrap: Self.bootstrap, scripts: [script], timeoutMilliseconds: 5_000)
        }

        let firstUpdate = try await host.evaluate(id: "first", command: ["type": "update"])
        let firstNextUpdate = try await host.evaluate(id: "first", command: ["type": "update"])
        let secondUpdate = try await host.evaluate(id: "second", command: ["type": "update"])
        XCTAssertEqual(firstUpdate, "1")
        XCTAssertEqual(firstNextUpdate, "2")
        XCTAssertEqual(secondUpdate, "1")

        try await host.close(id: "first")
        let secondNextUpdate = try await host.evaluate(id: "second", command: ["type": "update"])
        XCTAssertEqual(secondNextUpdate, "2")
        try await host.open(id: "first", bootstrap: Self.bootstrap, scripts: [script], timeoutMilliseconds: 5_000)
        let reopenedUpdate = try await host.evaluate(id: "first", command: ["type": "update"])
        XCTAssertEqual(reopenedUpdate, "1")
    }

    @MainActor
    func testWorkerPolicyRejectsDataFetchAndImport() async throws {
        let host = try await makeReadyHost()
        let script = """
            let fetchResult;
            let importResult;
            function start() {
                fetch('data:text/plain,fixture').then(
                    () => { fetchResult = 'allowed'; },
                    () => { fetchResult = 'blocked'; }
                );
                try {
                    importScripts('data:text/javascript,void%200');
                    importResult = 'allowed';
                } catch {
                    importResult = 'blocked';
                }
            }
            function update() {
                if (fetchResult) batch = fetchResult + '/' + importResult;
            }
            """
        try await host.open(id: "policy", bootstrap: Self.bootstrap, scripts: [script],
                            timeoutMilliseconds: 5_000)
        _ = try await host.evaluate(id: "policy", command: ["type": "start"])
        let deadline = ProcessInfo.processInfo.systemUptime + 5
        var reply = ""
        while reply.isEmpty && ProcessInfo.processInfo.systemUptime < deadline {
            reply = try await host.evaluate(id: "policy", command: ["type": "update"])
            if reply.isEmpty {
                try await Task.sleep(nanoseconds: 20_000_000)
            }
        }
        XCTAssertEqual(reply, "blocked/blocked")
        try await host.close(id: "policy")
    }
}
