// swift-tools-version:5.9
// IVRTOPCore: platform-independent logic of the Mac (and later iOS) app, ported from windows/src/IVRTOP.Dialer.Core.
// Setup links, activation links, phone numbers, log redaction, the call state machine and the registration policy.
// Tests run the shared vectors in contracts/test-vectors (the Windows tests run the same files).
import PackageDescription

let package = Package(
    name: "IVRTOPCore",
    platforms: [.macOS(.v13), .iOS(.v16)],
    products: [
        .library(name: "IVRTOPCore", targets: ["IVRTOPCore"]),
    ],
    targets: [
        .target(name: "IVRTOPCore"),
        .testTarget(name: "IVRTOPCoreTests", dependencies: ["IVRTOPCore"]),
    ]
)
