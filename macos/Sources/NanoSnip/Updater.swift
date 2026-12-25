import AppKit
import Foundation
import NanoSnipCore

// Refuse redirects, including redirects to other GitHub endpoints.
private final class ReleaseDelegate: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest) async -> URLRequest? {
        nil
    }
}

@MainActor
final class Updater {
    let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.4.0"
    private var available: UpdateChecker.Release?
    private var checking = false
    private var manual = false

    var menuTitle: String {
        if checking { return "正在检查更新…" }
        if let available { return "发现新版本 v\(available.version)…" }
        return "检查更新…"
    }

    func scheduleIfEnabled() {
        guard Settings.load().checkUpdatesOnStartup else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in
            guard let self, Settings.load().checkUpdatesOnStartup,
                  !self.checking, self.available == nil else { return }
            self.check(manual: false)
        }
    }

    func selectMenuItem() {
        if let available, !checking { show(available) } else { check(manual: true) }
    }

    func check(manual: Bool) {
        self.manual = self.manual || manual
        guard !checking else { return }
        checking = true
        Task {
            do {
                available = try await Self.fetch(version: version)
                if let available {
                    show(available)
                } else if self.manual {
                    alert("已是最新版 v\(version)", detail: "")
                }
            } catch {
                if self.manual {
                    alert("无法检查更新", detail: "无法获取 GitHub 发布信息，请检查网络或稍后重试。")
                }
            }
            checking = false
            self.manual = false
        }
    }

    private nonisolated static func fetch(version: String) async throws -> UpdateChecker.Release? {
        guard let url = URL(string: "https://api.github.com/repos/stenpten/NanoSnip/releases/latest") else {
            throw URLError(.badURL)
        }
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 5
        config.timeoutIntervalForResource = 5
        config.urlCache = nil
        config.httpShouldSetCookies = false
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        let session = URLSession(configuration: config, delegate: ReleaseDelegate(), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        var request = URLRequest(url: url, timeoutInterval: 5)
        request.httpMethod = "GET"
        request.setValue("*", forHTTPHeaderField: "Accept-Language")
        request.setValue("NanoSnip/\(version)", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await session.data(for: request)
        if let http = response as? HTTPURLResponse {
            if http.statusCode == 200, data.count <= 1_048_576 {
                return try UpdateChecker.available(data, current: version)
            }
            if http.statusCode == 403 || http.statusCode == 429 {
                return try await fetchViaRedirect(session: session, version: version)
            }
        }
        throw URLError(.badServerResponse)
    }

    private nonisolated static func fetchViaRedirect(session: URLSession, version: String) async throws -> UpdateChecker.Release? {
        guard let url = URL(string: "https://github.com/stenpten/NanoSnip/releases/latest") else {
            throw URLError(.badURL)
        }
        var request = URLRequest(url: url, timeoutInterval: 5)
        request.httpMethod = "HEAD"
        request.setValue("NanoSnip/\(version)", forHTTPHeaderField: "User-Agent")
        let (_, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse,
              (301...308).contains(http.statusCode),
              let location = http.value(forHTTPHeaderField: "Location") else {
            throw URLError(.badServerResponse)
        }
        return try UpdateChecker.available(redirectLocation: location, current: version)
    }

    private func show(_ release: UpdateChecker.Release) {
        let notes = release.body.trimmingCharacters(in: .whitespacesAndNewlines)
        let summary = notes.isEmpty ? "可前往 GitHub 查看更新说明。" : String(notes.prefix(500))
        alert("发现新版本 v\(release.version)", detail: summary, page: release.page)
    }

    private func alert(_ title: String, detail: String, page: URL? = nil) {
        NSApp.activate(ignoringOtherApps: true)
        let dialog = NSAlert()
        dialog.messageText = title
        dialog.informativeText = detail
        if page != nil { dialog.addButton(withTitle: "打开下载页") }
        dialog.addButton(withTitle: page == nil ? "好" : "稍后")
        if dialog.runModal() == .alertFirstButtonReturn, let page {
            NSWorkspace.shared.open(page)
        }
    }
}
