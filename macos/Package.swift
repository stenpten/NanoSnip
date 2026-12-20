// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "NanoSnip",
    platforms: [.macOS(.v13)],
    products: [
        .library(name: "NanoSnipCore", targets: ["NanoSnipCore"]),
        .executable(name: "NanoSnip", targets: ["NanoSnip"])
    ],
    targets: [
        .target(name: "NanoSnipCore"),
        .executableTarget(name: "NanoSnip", dependencies: ["NanoSnipCore"]),
        .testTarget(name: "NanoSnipTests", dependencies: ["NanoSnipCore"])
    ]
)
