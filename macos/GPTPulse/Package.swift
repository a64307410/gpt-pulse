// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "GPTPulse",
    platforms: [.macOS(.v13)],
    products: [.executable(name: "GPTPulse", targets: ["GPTPulse"])],
    targets: [
        .executableTarget(name: "GPTPulse", path: "Sources/GPTPulse"),
        .testTarget(name: "GPTPulseTests", dependencies: ["GPTPulse"])
    ]
)
