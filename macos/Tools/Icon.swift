import Foundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

enum IconError: Error { case render, write }

func makeIcon(side: Int, at url: URL) throws {
    guard let space = CGColorSpace(name: CGColorSpace.sRGB),
          let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8,
                              bytesPerRow: 0, space: space,
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
          let gradient = CGGradient(colorsSpace: space, colors: [
            CGColor(srgbRed: 0.10, green: 0.78, blue: 0.99, alpha: 1),
            CGColor(srgbRed: 0.12, green: 0.29, blue: 0.94, alpha: 1)
          ] as CFArray, locations: [0, 1]) else { throw IconError.render }
    ctx.scaleBy(x: CGFloat(side) / 1024, y: CGFloat(side) / 1024)
    let tile = CGRect(x: 100, y: 100, width: 824, height: 824)
    ctx.addPath(CGPath(roundedRect: tile, cornerWidth: 182, cornerHeight: 182, transform: nil))
    ctx.clip()
    ctx.drawLinearGradient(gradient, start: CGPoint(x: 175, y: 905), end: CGPoint(x: 800, y: 125), options: [])
    ctx.setStrokeColor(CGColor(gray: 1, alpha: 1))
    ctx.setLineWidth(64)
    ctx.setLineCap(.round)
    ctx.setLineJoin(.round)
    for _ in 0..<4 {
        ctx.move(to: CGPoint(x: 270, y: 412))
        ctx.addLine(to: CGPoint(x: 270, y: 270))
        ctx.addLine(to: CGPoint(x: 412, y: 270))
        ctx.strokePath()
        ctx.translateBy(x: 1024, y: 0)
        ctx.rotate(by: .pi / 2)
    }
    ctx.setFillColor(CGColor(gray: 1, alpha: 1))
    ctx.move(to: CGPoint(x: 363, y: 365))
    ctx.addLine(to: CGPoint(x: 456, y: 536))
    ctx.addLine(to: CGPoint(x: 384, y: 574))
    ctx.addLine(to: CGPoint(x: 662, y: 662))
    ctx.addLine(to: CGPoint(x: 574, y: 384))
    ctx.addLine(to: CGPoint(x: 536, y: 456))
    ctx.closePath()
    ctx.fillPath()
    guard let image = ctx.makeImage(),
          let output = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil)
    else { throw IconError.write }
    CGImageDestinationAddImage(output, image, nil)
    guard CGImageDestinationFinalize(output) else { throw IconError.write }
}

let folder = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
for size in [16, 32, 128, 256, 512] {
    for scale in 1...2 {
        let suffix = scale == 1 ? "" : "@2x"
        let file = folder.appendingPathComponent("icon_\(size)x\(size)\(suffix).png")
        try autoreleasepool { try makeIcon(side: size * scale, at: file) }
    }
}
