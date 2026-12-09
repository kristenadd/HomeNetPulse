import SwiftUI
import Charts

/// How much delay the fiber gateway adds, over time, with its restarts marked. A gateway whose delay
/// creeps up after each restart (as BGW320s on firmware 6.40.4 do) shows a rising line between restarts.
struct GatewayLatencyCard: View {
    @Environment(DashboardModel.self) private var model

    enum Span: Int, CaseIterable, Identifiable {
        case day = 1, threeDays = 3, week = 7, twoWeeks = 14
        var id: Int { rawValue }
        var label: String { rawValue == 1 ? "24 h" : "\(rawValue) d" }
        var seconds: TimeInterval { Double(rawValue) * 24 * 3600 }
        /// Bucket size so the chart has a few hundred points at most.
        var bucket: TimeInterval { [1: 300, 3: 900, 7: 1800, 14: 3600][rawValue, default: 3600] }
    }

    @State private var span: Span = .threeDays

    struct Point: Identifiable {
        var id: Date { date }
        var date: Date
        var ms: Double
        var spikes: Int
    }

    var body: some View {
        let samples = model.latency.samples
        let trend = model.latency.trend
        let now = Date()
        let start = now.addingTimeInterval(-span.seconds)
        let points = Self.points(samples.filter { $0.date >= start }, bucket: span.bucket)
        let restarts = trend.restarts.filter { $0 >= start }
        let top = Self.yTop(points)

        DetailCard(title: "Gateway Delay", systemImage: "chart.xyaxis.line") {
            if points.isEmpty {
                Text(samples.isEmpty
                     ? "Collecting… A point is added every refresh while HomeNet Pulse is running."
                     : "No measurements in this period.")
                    .font(.callout).foregroundStyle(.secondary).padding(.vertical, 12)
            } else {
                Chart {
                    ForEach(restarts, id: \.self) { r in
                        RuleMark(x: .value("Restart", r))
                            .foregroundStyle(.blue.opacity(0.6))
                            .lineStyle(StrokeStyle(lineWidth: 1, dash: [4, 3]))
                            .annotation(position: .top, alignment: .leading) {
                                Text("Restart").font(.caption2).foregroundStyle(.blue)
                            }
                    }
                    ForEach(points) { p in
                        // One line per restart cycle, so the drop at a restart isn't drawn as a slope.
                        LineMark(x: .value("Time", p.date), y: .value("Delay", min(p.ms, top)),
                                 series: .value("Cycle", trend.restarts.filter { $0 <= p.date }.count))
                            .interpolationMethod(.monotone)
                            .foregroundStyle(.teal)
                    }
                    ForEach(points.filter { $0.spikes > 0 }) { p in
                        PointMark(x: .value("Time", p.date), y: .value("Delay", min(p.ms, top)))
                            .foregroundStyle(.red)
                            .symbolSize(18)
                    }
                }
                .chartXScale(domain: start...now)
                .chartYScale(domain: 0...top)
                .chartYAxis {
                    AxisMarks(position: .leading) { v in
                        AxisGridLine()
                        AxisValueLabel { if let d = v.as(Double.self) { Text("\(d, specifier: "%.0f") ms") } }
                    }
                }
                .frame(height: 170)
                .padding(.top, 12)
                .padding(.bottom, 6)
            }
            DetailRow(key: "Last hour", value: trend.recentMs.map(LatencyTrend.ms), mono: false,
                      tint: trend.buildingUp ? .orange : nil)
            DetailRow(key: "After last restart", value: trend.baselineMs.map(LatencyTrend.ms), mono: false)
            DetailRow(key: "Trend", value: trend.recentMs == nil ? nil : (trend.buildingUp ? "Building up since the last restart" : "Steady"),
                      mono: false, tint: trend.buildingUp ? .orange : .green)
            DetailRow(key: "Missed or slow pings (24 h)", value: samples.isEmpty ? nil : "\(trend.spikes24h)", mono: false,
                      tint: trend.spikes24h > 0 ? .red : nil, last: true)
        } accessory: {
            Spacer(minLength: 8)
            Picker("Period", selection: $span) {
                ForEach(Span.allCases) { Text($0.label).tag($0) }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            .controlSize(.small)
        }
        Text("Ping time to the gateway minus ping time to the main AirPort, so Wi-Fi delay cancels out. A healthy gateway adds well under 1 ms. Red dots: the gateway missed pings or took over \(Int(LatencyTrend.spikeMs)) ms.")
            .font(.caption).foregroundStyle(.secondary)
    }

    /// Median delay per time bucket, with the number of missed or slow pings in each.
    static func points(_ samples: [LatencySample], bucket: TimeInterval) -> [Point] {
        let groups = Dictionary(grouping: samples) { floor($0.date.timeIntervalSince1970 / bucket) }
        return groups.compactMap { key, group -> Point? in
            let spikes = group.filter(\.isSpike).count
            guard let median = LatencyTrend.median(group.compactMap(\.extraMs)) ?? (spikes > 0 ? LatencyTrend.spikeMs : nil)
            else { return nil }
            return Point(date: Date(timeIntervalSince1970: key * bucket + bucket / 2), ms: median, spikes: spikes)
        }
        .sorted { $0.date < $1.date }
    }

    /// Top of the scale: room above typical values without one huge spike flattening everything.
    static func yTop(_ points: [Point]) -> Double {
        let v = points.map(\.ms).sorted()
        guard !v.isEmpty else { return 5 }
        let p95 = v[min(v.count - 1, Int(Double(v.count) * 0.95))]
        return max(3, (p95 * 1.4).rounded(.up))
    }
}
