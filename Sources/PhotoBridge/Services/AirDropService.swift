import AppKit

/// "Copy to iPhone": sends original files to an iPhone with AirDrop, which saves them straight into the
/// iPhone's Photos app at full quality. (iPhones don't accept files over the USB cable from other apps.)
///
/// SSD files are sent as they are. Photos-library items are first exported (untouched originals) into a
/// private temp folder owned by PhotoBridge; only that folder is removed afterwards.
@MainActor
final class AirDropService: NSObject, NSSharingServiceDelegate {
    private var active: (service: NSSharingService, staging: URL?)?
    var onFinish: ((Bool, String?) -> Void)?

    static var isAvailable: Bool { NSSharingService(named: .sendViaAirDrop) != nil }

    var isBusy: Bool { active != nil }

    /// Exports what's needed, then shows the AirDrop window to pick the iPhone.
    func send(_ items: [CompareItem], progress: @escaping (Int, Int) -> Void) async throws {
        guard !isBusy else { return }
        guard let service = NSSharingService(named: .sendViaAirDrop) else {
            throw AirDropError.unavailable
        }
        var urls: [URL] = []
        var staging: URL?
        for (n, item) in items.enumerated() {
            try Task.checkCancellation()
            if let file = item.file, FileManager.default.fileExists(atPath: file.url.path) {
                urls.append(file.url)
            } else if let photo = item.photo {
                let folder = staging ?? FileManager.default.temporaryDirectory
                    .appendingPathComponent("PhotoBridge-airdrop-\(UUID().uuidString)", isDirectory: true)
                staging = folder
                urls.append(try await PhotoLibraryService.shared.exportOriginal(id: photo.id, to: folder))
            }
            progress(n + 1, items.count)
        }
        guard !urls.isEmpty else { throw AirDropError.nothingToSend }
        guard service.canPerform(withItems: urls) else {
            Self.removeStaging(staging)
            throw AirDropError.cannotSend
        }
        service.delegate = self
        active = (service, staging)
        service.perform(withItems: urls)
    }

    nonisolated func sharingService(_ sharingService: NSSharingService, didShareItems items: [Any]) {
        Task { @MainActor in self.finish(ok: true, error: nil) }
    }

    nonisolated func sharingService(_ sharingService: NSSharingService, didFailToShareItems items: [Any], error: any Error) {
        let message = (error as NSError).code == NSUserCancelledError ? nil : error.localizedDescription
        Task { @MainActor in self.finish(ok: false, error: message) }
    }

    private func finish(ok: Bool, error: String?) {
        let staging = active?.staging
        active = nil
        // Give AirDrop a moment to release the files before removing our own temp copies.
        DispatchQueue.main.asyncAfter(deadline: .now() + 30) { Self.removeStaging(staging) }
        onFinish?(ok, error)
    }

    /// Only ever removes PhotoBridge's own "PhotoBridge-airdrop-…" temp folder.
    private static func removeStaging(_ url: URL?) {
        guard let url, url.lastPathComponent.hasPrefix("PhotoBridge-airdrop-"),
              url.path.hasPrefix(FileManager.default.temporaryDirectory.path) else { return }
        try? FileManager.default.removeItem(at: url)
    }

    enum AirDropError: LocalizedError {
        case unavailable, nothingToSend, cannotSend
        var errorDescription: String? {
            switch self {
            case .unavailable: "AirDrop isn't available on this Mac. Turn on Wi-Fi and Bluetooth."
            case .nothingToSend: "There's nothing to send."
            case .cannotSend: "AirDrop can't send these files."
            }
        }
    }
}
