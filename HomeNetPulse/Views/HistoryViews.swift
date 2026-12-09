import SwiftUI

/// Dashboard card listing the moments when part of the network changed health.
struct HistoryCard: View {
    @Environment(DashboardModel.self) private var model
    @State private var showAll = false
    @State private var shown: NetworkEvent?
    @State private var confirmClear = false
    private static let collapsedCount = 5

    var body: some View {
        let events = model.history.events
        let visible = showAll ? events : Array(events.prefix(Self.collapsedCount))
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .center, spacing: 12) {
                NodeIcon(systemName: "clock.arrow.circlepath", health: .unknown, size: Topology.iconSize)
                VStack(alignment: .leading, spacing: 2) {
                    Text("History").font(.headline)
                    Text(events.isEmpty ? "No changes yet" : "\(events.count) change\(events.count == 1 ? "" : "s")")
                        .font(.subheadline).foregroundStyle(.secondary)
                }
                Spacer(minLength: 8)
                if !events.isEmpty {
                    Button("Clear", role: .destructive) { confirmClear = true }
                        .buttonStyle(.bordered).controlSize(.small)
                        .confirmationDialog("Clear the history?", isPresented: $confirmClear, titleVisibility: .visible) {
                            Button("Clear History", role: .destructive) { model.history.clear() }
                            Button("Cancel", role: .cancel) {}
                        } message: {
                            Text("All \(events.count) events and their saved reports are deleted.")
                        }
                }
            }
            if events.isEmpty {
                Text("When a card changes between Healthy, Degraded and Down, the time and a full network report are saved here.")
                    .font(.caption).foregroundStyle(.secondary)
                    .padding(.leading, Topology.iconSize + 12)
            } else {
                VStack(spacing: 6) {
                    ForEach(visible) { e in
                        EventRow(event: e)
                            .contentShape(RoundedRectangle(cornerRadius: 10))
                            .onTapGesture { shown = e }
                            .accessibilityAddTraits(.isButton)
                            .accessibilityAction { shown = e }
                            .contextMenu {
                                Button { Clipboard.copy(e.report) } label: { Label("Copy Summary", systemImage: "doc.on.clipboard") }
                                Button(role: .destructive) { model.history.delete(e) } label: { Label("Delete", systemImage: "trash") }
                            }
                    }
                }
                if events.count > Self.collapsedCount {
                    HStack {
                        Spacer()
                        Button(showAll ? "Show Less" : "Show All \(events.count)") {
                            withAnimation(.snappy) { showAll.toggle() }
                        }
                        .buttonStyle(.bordered).controlSize(.small)
                    }
                }
            }
        }
        .padding(Topology.cardPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.cardBackground, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous)
            .strokeBorder(Color.secondary.opacity(0.2), lineWidth: 1))
        .sheet(item: $shown) { EventDetailSheet(event: $0) }
    }
}

private struct EventRow: View {
    var event: NetworkEvent

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: event.symbol)
                .foregroundStyle(event.tint)
                .font(.title3)
                .frame(width: 28)
            VStack(alignment: .leading, spacing: 2) {
                Text(event.title).font(.subheadline.weight(.semibold)).lineLimit(2)
                Text(event.date.formatted(date: .abbreviated, time: .standard))
                    .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            Image(systemName: "chevron.right").font(.caption.weight(.semibold)).foregroundStyle(.tertiary)
        }
        .padding(10)
        .background(Color.insetBackground, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
    }
}

/// The network report saved with an event, with a Copy button.
struct EventDetailSheet: View {
    var event: NetworkEvent
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    HStack(spacing: 12) {
                        Image(systemName: event.symbol)
                            .font(.largeTitle).foregroundStyle(event.tint)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(event.title).font(.title3.weight(.bold))
                            Text(event.date.formatted(date: .complete, time: .standard))
                                .font(.subheadline).foregroundStyle(.secondary)
                        }
                    }
                    if !event.changes.isEmpty {
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(Array(event.changes.enumerated()), id: \.offset) { _, c in
                            HStack(spacing: 6) {
                                Text(c.component).font(.callout.weight(.medium))
                                Spacer(minLength: 8)
                                HealthPill(health: c.fromHealth).fixedSize()
                                Image(systemName: "arrow.right").font(.caption).foregroundStyle(.secondary)
                                HealthPill(health: c.toHealth).fixedSize()
                            }
                        }
                    }
                    .padding(12)
                    .background(Color.cardBackground, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                    }
                    Text(event.report)
                        .font(.caption.monospaced())
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(12)
                        .background(Color.cardBackground, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                }
                .padding(18)
            }
            .background(Color.platformGroupedBackground)
            .navigationTitle("Network Change")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .primaryAction) {
                    CopyReportButton(title: "Copy Summary") { event.report }
                }
                ToolbarItem(placement: .cancellationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: 560, idealWidth: 640, minHeight: 560, idealHeight: 720)
        #endif
    }
}

private extension NetworkEvent {
    /// Notes (things the app did, like a restart) get their own icon rather than a health symbol.
    var symbol: String { note != nil ? "restart.circle.fill" : health.symbol }
    var tint: Color { note != nil ? .blue : health.color }
}
