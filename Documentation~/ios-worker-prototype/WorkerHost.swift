import WebKit

@available(iOS 15.0, *)
@MainActor
private final class LauncherResource: NSObject, WKURLSchemeHandler {
    static let scheme = "homl-worker"
    static let address = URL(string: "homl-worker://launcher/index.html")!

    private let html: Data

    init(html: String) {
        self.html = Data(html.utf8)
    }

    func webView(_ webView: WKWebView, start task: any WKURLSchemeTask) {
        guard task.request.url == Self.address, task.request.httpMethod == "GET" else {
            task.didFailWithError(URLError(.resourceUnavailable))
            return
        }

        let response = URLResponse(url: Self.address, mimeType: "text/html",
                                   expectedContentLength: html.count, textEncodingName: "utf-8")
        task.didReceive(response)
        task.didReceive(html)
        task.didFinish()
    }

    func webView(_ webView: WKWebView, stop task: any WKURLSchemeTask) {}
}

/// An iOS device-test host for the generated HOML launcher page.
@available(iOS 15.0, *)
@MainActor
final class WorkerHost: NSObject, WKNavigationDelegate {
    enum HostError: LocalizedError {
        case launcherUnavailable
        case launcherInterfaceMissing
        case invalidReply

        var errorDescription: String? {
            switch self {
            case .launcherUnavailable: return "The HOML Worker launcher is unavailable."
            case .launcherInterfaceMissing: return "The HOML Worker launcher interface did not initialize."
            case .invalidReply: return "The HOML Worker launcher returned an invalid reply."
            }
        }
    }

    private let webView: WKWebView
    private var initialNavigation: WKNavigation?
    private var allowsInitialNavigation = true
    private var closed = false
    private(set) var isReady = false
    private(set) var launcherError: (any Error)?

    /// Pass only the HTML generated and bundled by the host application.
    init(bundledLauncherHTML: String) {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = .nonPersistent()
        configuration.preferences.javaScriptCanOpenWindowsAutomatically = false
        configuration.setURLSchemeHandler(LauncherResource(html: bundledLauncherHTML),
                                          forURLScheme: LauncherResource.scheme)
        webView = WKWebView(frame: .zero, configuration: configuration)
        super.init()
        webView.navigationDelegate = self
        initialNavigation = webView.load(URLRequest(url: LauncherResource.address))
    }

    func open(id: String, bootstrap: String, scripts: [String], timeoutMilliseconds: Int) async throws {
        let reply = try await call(
            "return await globalThis.homlWorkerHost.open(id, bootstrap, scripts, timeoutMs);",
            arguments: ["id": id, "bootstrap": bootstrap, "scripts": scripts, "timeoutMs": timeoutMilliseconds])
        guard reply as? Bool == true else {
            throw HostError.invalidReply
        }
    }

    func waitUntilReady() async throws {
        let deadline = ProcessInfo.processInfo.systemUptime + 10
        while !closed && !isReady && launcherError == nil && ProcessInfo.processInfo.systemUptime < deadline {
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        if let launcherError { throw launcherError }
        guard isReady else { throw HostError.launcherUnavailable }
    }

    func evaluate(id: String, command: [String: Any]) async throws -> String {
        let reply = try await call(
            "return await globalThis.homlWorkerHost.evaluate(id, command);",
            arguments: ["id": id, "command": command])
        guard let batch = reply as? String, batch.utf8.count <= 16 * 1024 else {
            throw HostError.invalidReply
        }
        return batch
    }

    func close(id: String) async throws {
        _ = try await call("globalThis.homlWorkerHost.close(id);", arguments: ["id": id])
    }

    func shutdown() {
        guard !closed else { return }
        closed = true
        allowsInitialNavigation = false
        initialNavigation = nil
        if isReady {
            let view = webView
            Task { @MainActor in
                _ = try? await view.callAsyncJavaScript(
                    "globalThis.homlWorkerHost.shutdown();", arguments: [:], in: nil, contentWorld: .page)
            }
        } else {
            webView.stopLoading()
        }
        isReady = false
    }

    private func call(_ body: String, arguments: [String: Any]) async throws -> Any? {
        guard isReady else {
            throw HostError.launcherUnavailable
        }
        return try await webView.callAsyncJavaScript(body, arguments: arguments, in: nil, contentWorld: .page)
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard allowsInitialNavigation, action.targetFrame?.isMainFrame == true,
              action.request.url == LauncherResource.address else {
            decisionHandler(.cancel)
            return
        }
        allowsInitialNavigation = false
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard let initialNavigation, navigation === initialNavigation else { return }
        allowsInitialNavigation = false
        Task { @MainActor in
            do {
                let available = try await webView.callAsyncJavaScript(
                    """
                    const host = globalThis.homlWorkerHost;
                    return !!host && ['open', 'evaluate', 'close', 'shutdown'].every(
                        name => typeof host[name] === 'function');
                    """, arguments: [:], in: nil, contentWorld: .page)
                guard self.initialNavigation === initialNavigation else { return }
                guard available as? Bool == true else {
                    fail(HostError.launcherInterfaceMissing)
                    return
                }
                self.initialNavigation = nil
                isReady = true
            } catch {
                if self.initialNavigation === initialNavigation {
                    fail(error)
                }
            }
        }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!,
                 withError error: any Error) {
        if let initialNavigation, navigation === initialNavigation {
            fail(error)
        }
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) {
        if let initialNavigation, navigation === initialNavigation {
            fail(error)
        }
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        fail(HostError.launcherUnavailable)
    }

    private func fail(_ error: any Error) {
        isReady = false
        allowsInitialNavigation = false
        initialNavigation = nil
        launcherError = error
    }
}
