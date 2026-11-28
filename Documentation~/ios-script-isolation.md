# iOS JavaScript execution isolation

Prototype a dedicated Web Worker per active HOML document in an app-controlled `WKWebView`. Keep the launcher page under host control and use WebKit's nonpersistent website data store. The worker is the proposed boundary for document code. WebKit runs web content in a separate process and notifies the host if that process terminates. Worker termination provides a mechanism to test for interrupting a single document without restarting Unity. [WebKit process termination](https://developer.apple.com/documentation/webkit/wknavigationdelegate/webviewwebcontentprocessdidterminate(_:)) [WebKit data stores](https://developer.apple.com/documentation/webkit/wkwebsitedatastore) [HTML worker lifecycle](https://html.spec.whatwg.org/multipage/workers.html#terminate-a-worker)

## Prototype requirements

- Use app-owned launcher content and an explicit resource policy. Load document scripts through the existing host resource provider and pass their source as data. Preserve classic script order and the existing `start`, `update`, and `onClick` callbacks.
- Apply a restrictive Content Security Policy to the worker and reject external navigation and new windows in the host. Keep permissions, credentials, network operations, and sensor access in Unity. Treat every worker message as untrusted and reuse the existing operation policies, command limits, and delivery checks.
- Allow one evaluation in flight per document, with a host-monitored deadline. Test terminating the worker from the launcher after a timeout, dropping replies from the retired worker, and starting a fresh worker only when the host requests it. Verify recovery after WebKit process termination separately. [WebKit loading controls](https://developer.apple.com/documentation/webkit/wkwebview#Managing-the-loading-process)
- Create workers on demand and measure the cost of concurrent documents before choosing how many can remain live. Verify that pausing scheduled callbacks does not let background work continue beyond the host's intended budget.

The [worker protocol prototype](ios-worker-prototype/worker.js) uses a transferred message port for initialization, scheduled evaluations, and API replies. The [launcher module](ios-worker-prototype/launcher.mjs) limits each worker to one outstanding request, enforces deadlines, and checks reply size. Run `node --test Documentation~/ios-worker-prototype/launcher.test.mjs Documentation~/ios-worker-prototype/worker.test.cjs` to test both sides locally. The simulation covers classic script order, command delivery, and launcher timeout handling. WKWebView integration, policy enforcement, and actual worker termination require iOS verification.

## Acceptance on iOS

The [page builder](ios-worker-prototype/build-page.mjs) emits a self-contained UTF-8 HTML page on standard output. The page exposes `homlWorkerHost.open`, `evaluate`, and `close` for a native caller. After an evaluation deadline expires, close that document ID before reopening it. The generated policy denies connections and permits blob scripts for the classic worker. Verify policy inheritance and worker execution in WKWebView before enabling the prototype for external content.

Add [WorkerHost.swift](ios-worker-prototype/WorkerHost.swift) and the generated page to an iOS test target. Pass the bundled HTML to `WorkerHost` and wait for `isReady` before opening a document. The host sends source and commands as WebKit arguments and reports process loss through `launcherError`. The Swift host is a standalone device-test prototype and needs an Xcode build. [WebKit JavaScript arguments](https://developer.apple.com/documentation/webkit/wkwebview/callasyncjavascript(_:arguments:in:contentworld:))

For the [native smoke test](ios-worker-prototype/WorkerHostTests.swift), generate the UTF-8 resource with `node Documentation~/ios-worker-prototype/build-page.mjs --output homl-worker-launcher.html`. Add the HTML to the iOS test target's Copy Bundle Resources and add both Swift files to that target. Run the test in a host app on iOS 15 or later. The test covers ordered classic scripts, deadline expiry, a neighboring worker that remains usable, and reopening the expired document ID.

Generate a second test resource with `node Documentation~/ios-worker-prototype/build-page.mjs --bootstrap --output homl-bootstrap.js` and add it to Copy Bundle Resources. The API round-trip test reads this resource from the bundle and verifies that a simulated host response becomes a HOML scene command.

For the Unity sample, generate `homl-worker-launcher.txt` with `--output` and import it into the Unity host project's Assets folder as a TextAsset. Add `HOML_EXPERIMENTAL_IOS_WORKER` to the iOS scripting define symbols and assign the asset to the sample component's Worker Launcher field.

In an on-device Unity Profiler capture, `HOML.DocumentScheduler.Update` shows the scheduler's main-thread cost, and each `HOML.JavaScript.Worker.Dispatch` sample marks a request issued by the worker runtime. Compare dispatch counts across active, throttled, and suspended documents. The dispatch duration measures the Unity-side submission work. Measure WebKit process memory separately on the device during load, steady state, and after unloading all documents.

For a Unity device trial, include [IosWorkerTransport.cs](ios-worker-prototype/IosWorkerTransport.cs) in the Unity host project and compile [WorkerNativeBridge.swift](ios-worker-prototype/WorkerNativeBridge.swift) and `WorkerHost.swift` into the iOS player target. Pass the generated bundled HTML to `new HomlJavaScriptWorkerRuntime(new IosWorkerTransport(html))` and attach it using the existing document policies. This transport creates a WebKit host per document. Verify the ABI on an IL2CPP device build before using it, and measure the per-document WebKit memory cost before deploying multiple scenes.

To exercise the Mobile JavaScript Host sample on iOS, set the `HOML_EXPERIMENTAL_IOS_WORKER` scripting define for the iOS build and assign the generated HTML as the sample's Worker Launcher `TextAsset`. Use the sample's flat material template setting so the player includes its shader. The sample reports success when both a simulated host API reply and an authorized pointer selection move the indicator.

1. Verify ordered scripts, authorized API response delivery, and click-to-model updates on an iOS device.
2. Use a controlled endpoint and device-side observations to verify that document code cannot contact the network, prompt for permissions, or reach another document's data. Cover the network-capable APIs available in the target WebKit versions, including worker imports and connections.
3. Run a long-running evaluation and a bounded memory-pressure test. Verify that Unity remains responsive, a neighboring document continues to work or recovers predictably, and the affected document can be disposed and reopened. Record termination and memory behavior on the supported devices.

The existing JavaScriptCore adapter is available through `CreateForTrustedScripts()`. Enable an untrusted-content mode only after the device checks above pass.
