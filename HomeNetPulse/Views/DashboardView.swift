import SwiftUI

enum Route: Hashable {
    case devices
    case internet
    case gateway
    case station(String)
}

struct DashboardView: View {
    @Environment(DashboardModel.self) private var model
    @Environment(AppSettings.self) private var settings
    @State private var showSettings = false
    @State private var path = NavigationPath()
    @State private var inspected: Route?
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    #endif

    /// Mac and iPad show details in a side inspector; iPhone pushes a new screen.
    private var usesInspector: Bool {
        #if os(macOS)
        true
        #else
        horizontalSizeClass == .regular
        #endif
    }

    /// Show details requested from the menu bar (never toggles closed).
    private func showRequestedRoute() {
        guard let route = model.requestedRoute else { return }
        model.requestedRoute = nil
        if usesInspector {
            withAnimation(.snappy) { inspected = route }
        } else {
            path = NavigationPath([route])
        }
    }

    private func open(_ route: Route) {
        if usesInspector {
            withAnimation(.snappy) { inspected = (inspected == route) ? nil : route }
        } else {
            path.append(route)
        }
    }

    private var inspectorShown: Binding<Bool> {
        Binding(get: { usesInspector && inspected != nil },
                set: { shown in
                    #if os(macOS)
                    // macOS reports the inspector as dismissed when a dialog shown from inside it
                    // closes; the panel is closed only via its ✕ button there.
                    _ = shown
                    #else
                    if !shown { inspected = nil }
                    #endif
                })
    }

    @ViewBuilder private func destination(_ route: Route, inInspector: Bool) -> some View {
        let close: (() -> Void)? = inInspector ? { withAnimation(.snappy) { inspected = nil } } : nil
        switch route {
        case .internet: InternetDetailView(onClose: close)
        case .devices: DevicesDetailView(onClose: close)
        case .gateway: GatewayDetailView(onClose: close)
        case .station(let id):
            if let s = model.baseStations.first(where: { $0.id == id }) { BaseStationDetail(station: s, onClose: close) }
            else { ContentUnavailableView("Base station not found", systemImage: "wifi.router") }
        }
    }

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                if model.onLocalNetwork == false {
                    ConnectToWiFiView()
                } else {
                    dashboardScroll
                }
            }
            .background(Color.platformGroupedBackground)
            .navigationTitle(AppInfo.displayName)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .navigationDestination(for: Route.self) { destination($0, inInspector: false) }
            #if os(macOS)
            .inspector(isPresented: inspectorShown) {
                Group {
                    if let inspected { destination(inspected, inInspector: true) }
                }
                .inspectorColumnWidth(min: 340, ideal: 400, max: 520)
            }
            #endif
            .refreshable { await model.refresh() }
            .toolbar { toolbarContent }
            .sheet(isPresented: $showSettings) { settingsSheet }
        }
        .task { model.start() }
        .onAppear { showRequestedRoute() }
        .onChange(of: model.requestedRoute) { showRequestedRoute() }
        #if os(iOS)
        .onChange(of: horizontalSizeClass) { _, size in
            // Going compact (Slide Over, split view) with details open: push them instead.
            if size == .compact, let r = inspected {
                inspected = nil
                path.append(r)
            }
        }
        #endif
    }

    // MARK: Layout

    /// The dashboard; on iPad (regular width) with a side panel for details.
    @ViewBuilder private var dashboardScroll: some View {
        #if os(iOS)
        // iPad uses our own side panel instead of .inspector: the system inspector sometimes kept its
        // width after rotating landscape -> portrait, leaving an empty strip until it was toggled.
        GeometryReader { geo in
            // Explicit widths that always add up to the screen, so neither column can push the other
            // off-screen (in portrait the dashboard's content otherwise claimed a little extra).
            let showPanel = usesInspector && inspected != nil
            let panelWidth = min(420, max(300, (geo.size.width * 0.42).rounded()))
            HStack(spacing: 0) {
                dashboardList
                    .frame(width: showPanel ? geo.size.width - panelWidth - 1 : geo.size.width)
                if showPanel, let inspected {
                    Divider().ignoresSafeArea()
                    destination(inspected, inInspector: true)
                        .environment(\.inSidePanel, true)
                        .frame(width: panelWidth)
                        .background(Color.platformGroupedBackground)
                        .transition(.move(edge: .trailing))
                }
            }
            .animation(.snappy, value: inspected)
        }
        #else
        dashboardList
        #endif
    }

    private var dashboardList: some View {
            ScrollView {
                VStack(spacing: 0) {
                    VerificationBanner()
                        .padding(.bottom, 18)
                    internetNode
                    TopologyConnector(health: model.gatewayHealth == .down ? .down : model.internetHealth,
                                      label: ispHopLabel)
                    gatewayNode
                    TopologyConnector(health: model.mainRouter?.health ?? .unknown,
                                      label: model.routerPing.map { "\(settings.routerBaseURL?.host() ?? "gateway") · \($0.shortSummary)" })
                    routerNode
                    if !model.extenders.isEmpty {
                        TopologyConnector(health: model.extendersHealth, label: nil)
                        extendersNode
                    }
                    devicesNode
                        .padding(.top, 28)
                    HistoryCard()
                        .padding(.top, 16)
                    footer
                }
                .padding(16)
                .frame(maxWidth: 760)
                .frame(maxWidth: .infinity)
            }
    }

    @ToolbarContentBuilder private var toolbarContent: some ToolbarContent {
                ToolbarItem(placement: .primaryAction) {
                    Button { Task { await model.refresh() } } label: {
                        if model.isRefreshing { ProgressView().controlSize(.small) }
                        else { Label("Refresh", systemImage: "arrow.clockwise") }
                    }
                    .keyboardShortcut("r")
                    .disabled(model.isRefreshing)
                }
                ToolbarItem(placement: .primaryAction) {
                    CopyReportButton(title: "Copy Details", iconOnly: true) { NetworkReport.network(model) }
                }
                ToolbarItem(placement: .primaryAction) {
                    Button { showSettings = true } label: { Label("Settings", systemImage: "gearshape") }
                }
            }

    private var settingsSheet: some View {
                NavigationStack {
                    SettingsView()
                        .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") {
                            #if os(macOS)
                            NSApp.keyWindow?.makeFirstResponder(nil)   // commit a pasted access code before closing
                            #endif
                            DispatchQueue.main.async { showSettings = false }
                        } } }
                }
                #if os(macOS)
                .frame(minWidth: 520, minHeight: 620)
                #endif
            }

    private var ispHopLabel: String? {
        guard let gw = model.broadband?.gatewayIPv4 else { return nil }
        if let r = model.devicePings.first(where: { $0.host == gw })?.result { return "ISP \(gw) · \(r.shortSummary)" }
        return "ISP gateway \(gw)"
    }

    // MARK: Internet

    private var internetNode: some View {
        TopologyNode(title: "Internet", subtitle: model.broadband?.wanIPv4.map { "WAN \($0)" },
                     icon: "globe", health: model.internetHealth) {
            VStack(alignment: .leading, spacing: 12) {
                MetricGrid(items: settings.pingTargets.map { t in
                    let r = model.internetPings[t]
                    return .init(label: t, value: r?.shortSummary ?? "testing…", tint: r?.tint)
                } + [Self.dnsMetric(model.primaryDNSResult, checking: model.dnsChecking)])
                detailsFooter(.internet)
            }
        }
        .tappableCard { open(.internet) }
        .selectedOutline(inspected == .internet)
        .copyMenu(title: "Internet", items: [.init(label: "WAN IP", value: model.broadband?.wanIPv4)]
                  + settings.pingTargets.map { .init(label: $0, value: model.internetPings[$0]?.shortSummary) })
    }

    // MARK: Gateway

    private var gatewayNode: some View {
        let b = model.broadband
        return TopologyNode(title: "Fiber Gateway", subtitle: settings.routerBaseURL?.host() ?? settings.routerURL,
                            icon: "fibrechannel", health: model.gatewayHealth,
                            statusText: model.routerReachable == false ? "Unreachable" : nil) {
            VStack(alignment: .leading, spacing: 12) {
                MetricGrid(items: [
                    .init(label: "Line", value: b?.lineState, tint: b?.lineState?.lowercased().contains("up") == true ? .green : nil),
                    .init(label: "Link", value: b?.speedMbps.map { Self.formatSpeed($0) }),
                    .init(label: "Speed Test", value: model.speedTestRunning ? "Testing…" : model.latestSpeedRun.map(Self.speedSummary)),
                    .init(label: "Fiber (PON)", value: b?.ponFriendly,
                          tint: b?.ponHealthy.map { $0 ? Color.green : Color.red }),
                    .init(label: "ISP Gateway", value: b?.gatewayIPv4),
                    .init(label: "ISP DNS", value: b?.primaryDNS),
                    .init(label: "Web UI", value: model.routerLatencyMs.map { String(format: "%.0f ms", $0) }),
                    .init(label: "Optics", value: model.fiber?.summary, tint: model.fiber.flatMap { Self.opticsTint($0.status) }),
                ])
                if let err = model.routerError {
                    Label(err, systemImage: "exclamationmark.triangle.fill")
                        .font(.caption).foregroundStyle(.orange)
                        .padding(.leading, Topology.iconSize + 12)
                }
                ViewThatFits(in: .horizontal) {
                    gatewayActions(compact: false)
                    gatewayActions(compact: true)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .lineLimit(1)
                .padding(.leading, Topology.iconSize + 12)
            }
        }
        .contentShape(RoundedRectangle(cornerRadius: 16))
        .tappableCard { open(.gateway) }
        .selectedOutline(inspected == .gateway)
        .copyMenu(title: "Fiber Gateway", items: [
            .init(label: "Gateway Address", value: settings.routerBaseURL?.host()),
            .init(label: "WAN IP", value: b?.wanIPv4),
            .init(label: "ISP Gateway", value: b?.gatewayIPv4),
            .init(label: "Primary DNS", value: b?.primaryDNS),
            .init(label: "Secondary DNS", value: b?.secondaryDNS),
            .init(label: "WAN MAC", value: b?.wanMAC),
            .init(label: "Fiber (PON)", value: b?.ponStatus),
        ])
    }

    private func gatewayActions(compact: Bool) -> some View {
        HStack(spacing: 8) {
            Button {
                Task { await model.runDevicePings() }
            } label: {
                if model.devicePings.contains(where: \.running) {
                    HStack(spacing: 6) { ProgressView().controlSize(.small); Text("Pinging…") }
                } else {
                    Label(compact ? "Ping" : "Ping from Gateway", systemImage: "dot.radiowaves.left.and.right")
                }
            }
            .disabled(model.devicePings.contains(where: \.running) || model.routerReachable != true)
            RebootButton(compact: true)
            Spacer(minLength: 0)
            ManageGatewayButton(compact: compact)
            DetailsButton(sidebar: usesInspector, iconOnly: compact) { open(.gateway) }
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    static func copyItems(for s: BaseStation) -> [CopyItem] {
        [
            .init(label: "Name", value: s.name),
            .init(label: "IP Address", value: s.ipAddress),
            .init(label: "Ethernet MAC", value: s.ethernetMAC),
            .init(label: "Wireless MAC", value: s.wirelessMAC),
            .init(label: "Wi-Fi Network", value: s.networkName),
            .init(label: "Firmware", value: s.firmware),
            .init(label: "Model", value: s.modelName),
        ]
    }

    static func dnsMetric(_ r: DNSServerResult?, checking: Bool) -> MetricGrid.Item {
        guard let r else { return .init(label: "DNS", value: checking ? "testing…" : nil) }
        let text: String = switch r.health {
        case .good: "OK · \(r.summary)"
        case .degraded: "Partial · \(r.summary)"
        case .down: "Failing"
        case .unknown: "—"
        }
        return .init(label: "DNS", value: text, tint: r.health == .good ? nil : r.health.color)
    }

    static func opticsTint(_ s: OpticalMetric.Status) -> Color? {
        switch s { case .ok: nil; case .warning: .orange; case .alarm: .red }
    }

    /// "↓1296 ↑1290 Mbps"
    static func speedSummary(_ run: SpeedTestRun) -> String {
        let d = run.download?.mbps.map { "↓\(Int($0.rounded()))" }
        let u = run.upload?.mbps.map { "↑\(Int($0.rounded()))" }
        return ([d, u].compactMap { $0 } + ["Mbps"]).joined(separator: " ")
    }

    static func formatSpeed(_ mbps: String) -> String {
        guard let v = Double(mbps) else { return "\(mbps) Mbps" }
        return v >= 1000 ? String(format: "%g Gbps", v / 1000) : "\(mbps) Mbps"
    }

    // MARK: Router

    @ViewBuilder private var routerNode: some View {
        if let r = model.mainRouter {
            TopologyNode(title: r.name, subtitle: r.ipAddress ?? "resolving…", icon: "wifi.router.fill", health: r.health,
                         connected: model.isConnected(r) ? model.wifi : nil) {
                VStack(alignment: .leading, spacing: 12) {
                    stationMetrics(r)
                    detailsFooter(.station(r.id), manageAirPort: true)
                }
            }
                .contentShape(RoundedRectangle(cornerRadius: 16))
                .tappableCard { open(.station(r.id)) }
                .copyMenu(title: r.name, items: Self.copyItems(for: r))
                .selectedOutline(inspected == .station(r.id))
        } else {
            TopologyNode(title: "Router", subtitle: model.discoveryError ?? "Searching for AirPort base stations…",
                         icon: "wifi.router", health: .unknown) { EmptyView() }
        }
    }

    // MARK: Extenders

    private var extendersNode: some View {
        TopologyNode(title: "Other Base Stations", subtitle: "\(model.extenders.count) extender\(model.extenders.count == 1 ? "" : "s")",
                     icon: "point.3.connected.trianglepath.dotted", health: model.extendersHealth) {
            VStack(spacing: 8) {
                ForEach(model.extenders) { s in
                    Group {
                        HStack(spacing: 12) {
                            NodeIcon(systemName: "wifi.router", health: s.health, size: 32)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(s.name).font(.subheadline.weight(.semibold)).lineLimit(1)
                                Text([s.ipAddress ?? "resolving…", s.ping?.shortSummary].compactMap { $0 }.joined(separator: " · "))
                                    .font(.caption.monospacedDigit()).foregroundStyle(s.ping?.tint ?? .secondary).lineLimit(1)
                                Text([s.modelName, model.mainRouter.flatMap { s.backhaul(to: $0) }.map { "\($0.label) backhaul" }]
                                    .compactMap { $0 }.joined(separator: " · "))
                                    .font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                                if model.isConnected(s), let wifi = model.wifi {
                                    ConnectedBadge(wifi: wifi, compact: !usesInspector).padding(.top, 2)
                                }
                            }
                            Spacer(minLength: 4)
                            HealthPill(health: s.health).fixedSize()
                            ManageAirPortButton(compact: !usesInspector)
                            DetailsButton(sidebar: usesInspector, iconOnly: !usesInspector) { open(.station(s.id)) }
                        }
                        .padding(10)
                        .background(Color.insetBackground, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                        .contentShape(RoundedRectangle(cornerRadius: 10))
                    }
                    .tappableCard { open(.station(s.id)) }
                    .copyMenu(title: s.name, items: Self.copyItems(for: s))
                    .selectedOutline(inspected == .station(s.id), cornerRadius: 10)
                }
            }
        }
    }

    // MARK: Devices

    private var devicesNode: some View {
        let devices = model.lanDevices
        let named = devices.filter { $0.hostName != nil }.count
        let slow = devices.filter { ($0.latencyMs ?? 0) > 100 }.count
        return TopologyNode(title: "Devices on Network",
                            subtitle: model.lanInterface?.cidr,
                            icon: "laptopcomputer.and.iphone",
                            health: devices.isEmpty ? .unknown : .good,
                            statusText: model.lanScanning ? "Scanning…" : (devices.isEmpty ? nil : "\(devices.count) found")) {
            VStack(alignment: .leading, spacing: 12) {
                if model.lanScanning && devices.isEmpty {
                    ProgressView(value: model.lanProgress).padding(.leading, Topology.iconSize + 12)
                } else {
                    MetricGrid(items: [
                        .init(label: "Devices", value: devices.isEmpty ? nil : "\(devices.count)"),
                        .init(label: "Named", value: devices.isEmpty ? nil : "\(named)"),
                        .init(label: "Private MACs", value: devices.contains { $0.mac != nil } ? "\(devices.filter(\.isPrivateMAC).count)" : nil),
                        .init(label: "Slow (>100 ms)", value: devices.isEmpty ? nil : "\(slow)", tint: slow > 0 ? .orange : nil),
                        .init(label: "Last scan", value: model.lastLANScan.map { $0.formatted(date: .omitted, time: .shortened) }),
                    ])
                }
                detailsFooter(.devices)
            }
        }
        .contentShape(RoundedRectangle(cornerRadius: 16))
        .tappableCard { open(.devices) }
        .selectedOutline(inspected == .devices)
    }

    private func stationMetrics(_ s: BaseStation) -> some View {
        MetricGrid(items: [
            .init(label: "Ping", value: s.ping?.shortSummary, tint: s.ping?.tint),
            .init(label: "Model", value: s.modelName),
            .init(label: "Firmware", value: s.firmware),
            .init(label: "Wi-Fi", value: s.networkName),
            .init(label: "5 GHz", value: s.channel5.map { "Channel \($0)" }),
            .init(label: "2.4 GHz", value: s.channel24.map { "Channel \($0)" }),
        ])
    }

    /// Bottom-right Details button, aligned with the gateway card's action row.
    private func detailsFooter(_ route: Route, manageAirPort: Bool = false) -> some View {
        HStack(spacing: 8) {
            Spacer()
            if manageAirPort { ManageAirPortButton() }
            DetailsButton(sidebar: usesInspector) { open(route) }
        }
        .padding(.leading, Topology.iconSize + 12)
    }

    private var footer: some View {
        Group {
            if let last = model.lastRefresh {
                Text("Updated \(last.formatted(date: .omitted, time: .standard)) · auto-refresh every \(Int(settings.refreshInterval))s")
            } else {
                Text("Checking your network…")
            }
        }
        .font(.caption).foregroundStyle(.secondary)
        .padding(.top, 20)
    }
}

// MARK: - Verification banner

struct VerificationBanner: View {
    @Environment(DashboardModel.self) private var model

    var body: some View {
        let (icon, color, title, detail, showTrust): (String, Color, String, String?, Bool) = {
            switch model.verification {
            case .checking: ("hourglass", .secondary, "Checking network identity…", nil, false)
            case .notConfigured: ("questionmark.diamond.fill", .orange, "Network not yet trusted",
                                  "Trust it to verify by your base stations' and gateway's MAC addresses.", true)
            case .verified(let d): ("checkmark.shield.fill", .green, "Verified: your network", d, false)
            case .mismatch(let d): ("exclamationmark.shield.fill", .red, "Not your network", d, false)
            }
        }()
        HStack(spacing: 12) {
            Image(systemName: icon).font(.title2).foregroundStyle(color)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.subheadline.weight(.semibold))
                if let detail { Text(detail).font(.caption).foregroundStyle(.secondary) }
            }
            Spacer()
            if showTrust {
                Button("Trust") { model.trustCurrentNetwork() }
                    .buttonStyle(.borderedProminent).controlSize(.small)
                    .disabled(model.baseStations.isEmpty && model.broadband == nil)
            }
        }
        .padding(12)
        .background(color.opacity(0.1), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
    }
}

// MARK: - Reboot

struct RebootButton: View {
    @Environment(DashboardModel.self) private var model
    @Environment(AppSettings.self) private var settings
    var compact = false
    var prominent = false
    @State private var confirm = false

    var body: some View {
        Button(role: prominent ? nil : .destructive) { confirm = true } label: {
            if model.rebooting { HStack(spacing: 6) { ProgressView().controlSize(.small); Text("Rebooting…") } }
            else { Label(compact ? "Reboot" : "Reboot Fiber Gateway", systemImage: "restart.circle") }
        }
        // The destructive role would make a prominent button red; keep it the accent color unless the internet is down.
        .tint(model.internetDown ? .red : (prominent ? .accentColor : nil))
        .disabled(model.rebooting || settings.routerPassword.isEmpty)
        .help(settings.routerPassword.isEmpty ? "Add the Device Access Code in Settings to enable reboot." : "Restart the gateway")
        .confirmationDialog("Reboot the fiber gateway?", isPresented: $confirm, titleVisibility: .visible) {
            Button("Reboot Gateway", role: .destructive) { Task { await model.rebootRouter() } }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(model.internetDown
                 ? "The internet is unreachable. Rebooting takes the whole network offline for a few minutes."
                 : "The internet currently looks reachable. Rebooting takes the whole network offline for a few minutes.")
        }
    }
}

extension Color {
    /// Raised card surface: white on iOS grouped backgrounds, subtle grey on macOS.
    static var cardBackground: Color {
        #if os(iOS)
        Color(uiColor: .secondarySystemGroupedBackground)
        #else
        Color.primary.opacity(0.04)
        #endif
    }
    /// Surface for rows nested inside a card.
    static var insetBackground: Color {
        #if os(iOS)
        Color(uiColor: .tertiarySystemGroupedBackground)
        #else
        Color(nsColor: .textBackgroundColor)
        #endif
    }
    static var platformGroupedBackground: Color {
        #if os(iOS)
        Color(uiColor: .systemGroupedBackground)
        #else
        Color(nsColor: .windowBackgroundColor)
        #endif
    }
}
