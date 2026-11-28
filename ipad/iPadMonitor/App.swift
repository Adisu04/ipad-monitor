import SwiftUI
import UIKit

@main
struct IPadMonitorApp: App {
    var body: some Scene {
        WindowGroup {
            MonitorScreen()
                .ignoresSafeArea()
                .statusBarHidden(true)
                .persistentSystemOverlays(.hidden)
                .onAppear { UIApplication.shared.isIdleTimerDisabled = true }
        }
    }
}

struct MonitorScreen: UIViewControllerRepresentable {
    func makeUIViewController(context: Context) -> MonitorViewController { MonitorViewController() }
    func updateUIViewController(_ vc: MonitorViewController, context: Context) {}
}
