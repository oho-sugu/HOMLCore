import Foundation
import XCTest

@available(iOS 15.0, *)
final class WorkerHostTests: XCTestCase {
    @MainActor
    func testClassicScriptOrderAndWorkerRecovery() async throws {
        let bundle = Bundle(for: WorkerHostTests.self)
        let url = try XCTUnwrap(bundle.url(forResource: "homl-worker-launcher", withExtension: "html"))
        let host = WorkerHost(bundledLauncherHTML: try String(contentsOf: url, encoding: .utf8))
        let deadline = ProcessInfo.processInfo.systemUptime + 10
        while !host.isReady && host.launcherError == nil &&
            ProcessInfo.processInfo.systemUptime < deadline {
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        if let error = host.launcherError {
            throw error
        }
        guard host.isReady else {
            XCTFail("WKWebView launcher did not become ready.")
            return
        }

        let bootstrap = """
            let batch = '';
            globalThis.__homlDrain = () => { const result = batch; batch = ''; return result; };
            globalThis.__homlComplete = () => {};
            """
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
}
