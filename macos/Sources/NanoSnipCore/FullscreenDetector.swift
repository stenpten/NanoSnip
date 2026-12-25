import CoreGraphics

public enum FullscreenDetector {
    // Both window and display bounds use Quartz global points, including negative origins.
    public static func isFullscreenWindow(bounds: CGRect, layer: Int, ownerPID: Int32,
                                          frontmostPID: Int32, ownPID: Int32, displays: [CGRect]) -> Bool {
        guard layer == 0, ownerPID > 0, ownerPID == frontmostPID, ownerPID != ownPID,
              !bounds.isEmpty, !bounds.isInfinite else { return false }
        return displays.contains { display in
            !display.isEmpty && !display.isInfinite && bounds.contains(display)
        }
    }
}
