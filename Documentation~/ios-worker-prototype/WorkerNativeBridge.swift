import Foundation

// All entry points and callbacks run on the Unity main thread.
// Callback bytes are valid only for the duration of the callback.
@available(iOS 15.0, *)
@MainActor
@_cdecl("HomlWorkerHostCreate")
public func homlWorkerHostCreate(_ html: UnsafePointer<CChar>?) -> UnsafeMutableRawPointer? {
    guard let html, let source = String(validatingUTF8: html) else { return nil }
    return Unmanaged.passRetained(WorkerHost(bundledLauncherHTML: source)).toOpaque()
}

@available(iOS 15.0, *)
@MainActor
@_cdecl("HomlWorkerHostRelease")
public func homlWorkerHostRelease(_ handle: UnsafeMutableRawPointer?) {
    guard let handle else { return }
    let retained = Unmanaged<WorkerHost>.fromOpaque(handle)
    retained.takeUnretainedValue().shutdown()
    retained.release()
}

@available(iOS 15.0, *)
@MainActor
@_cdecl("HomlWorkerHostRequest")
public func homlWorkerHostRequest(_ handle: UnsafeMutableRawPointer?, _ requestId: Int32,
                                  _ json: UnsafePointer<CChar>?,
                                  _ reply: @convention(c) (Int32, Int32, UnsafePointer<CChar>?) -> Void) {
    guard let handle, let json, let source = String(validatingUTF8: json) else {
        reply(requestId, 0, nil)
        return
    }

    let host = Unmanaged<WorkerHost>.fromOpaque(handle).takeUnretainedValue()
    Task { @MainActor in
        do {
            let result = try await dispatch(source, to: host)
            result.withCString { reply(requestId, 1, $0) }
        } catch {
            let details = error as NSError
            let message = (details.userInfo["WKJavaScriptExceptionMessage"] as? String) ?? details.localizedDescription
            String(message.prefix(512)).withCString { reply(requestId, 0, $0) }
        }
    }
}

@available(iOS 15.0, *)
@MainActor
private func dispatch(_ json: String, to host: WorkerHost) async throws -> String {
    guard let request = try JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any],
          let id = request["id"] as? String, let operation = request["operation"] as? String else {
        throw WorkerHost.HostError.invalidReply
    }

    switch operation {
    case "open":
        guard let bootstrap = request["bootstrap"] as? String,
              let scripts = request["scripts"] as? [String],
              let timeout = request["timeoutMilliseconds"] as? Int else {
            throw WorkerHost.HostError.invalidReply
        }
        try await host.waitUntilReady()
        try await host.open(id: id, bootstrap: bootstrap, scripts: scripts, timeoutMilliseconds: timeout)
        return ""
    case "evaluate":
        guard let command = request["command"] as? [String: Any] else {
            throw WorkerHost.HostError.invalidReply
        }
        return try await host.evaluate(id: id, command: command)
    case "close":
        try await host.close(id: id)
        return ""
    default:
        throw WorkerHost.HostError.invalidReply
    }
}
