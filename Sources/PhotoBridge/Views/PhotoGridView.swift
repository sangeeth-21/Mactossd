import SwiftUI

struct PhotoGridView: View {
    @Environment(AppModel.self) private var model
    @FocusState private var focused: Bool

    var body: some View {
        let size = model.thumbnailSize
        let columns = [GridItem(.adaptive(minimum: size, maximum: size * 1.45), spacing: 12)]
        ScrollView {
            if model.isGrouped {
                // Year › Month sections; month headers stay pinned while scrolling.
                LazyVGrid(columns: columns, spacing: 16, pinnedViews: [.sectionHeaders]) {
                    ForEach(model.sections) { section in
                        Section {
                            ForEach(section.items) { cell($0, size) }
                        } header: {
                            MonthHeader(section: section)
                        }
                    }
                }
                .padding(.horizontal, 16)
                .padding(.bottom, 16)
            } else {
                LazyVGrid(columns: columns, spacing: 16) {
                    ForEach(model.visibleItems) { cell($0, size) }
                }
                .padding(16)
            }
        }
        .background(Color(nsColor: .controlBackgroundColor))
        .focusable()
        .focused($focused)
        .focusEffectDisabled()
        .onKeyPress(.space) { model.openViewer(); return .handled }
        .onKeyPress(.return) { model.openViewer(); return .handled }
        .onKeyPress(.escape) {
            if model.selectMode { model.selectMode = false } else { model.clearSelection() }
            return .handled
        }
        .onKeyPress(.delete) { model.requestDeleteSelection(); return .handled }
        .onCommand(#selector(NSResponder.selectAll(_:))) { model.selectAllVisible() }
        .onAppear { focused = true }
    }

    private func cell(_ item: CompareItem, _ size: Double) -> some View {
        ThumbnailCell(item: item, size: size, isSelected: model.selection.contains(item.id),
                      selectMode: model.selectMode,
                      copies: model.duplicateGroup(for: item)?.itemIDs.count ?? 0)
            .onTapGesture { model.handleClick(on: item); focused = true }
            .onDrag { model.dragProvider(for: item) }
            .contextMenu { ItemContextMenu(item: item) }
    }
}

/// Section header: the year title (on the first month of each year) and the month bar with
/// count, size, Select and copy actions for the whole month.
struct MonthHeader: View {
    @Environment(AppModel.self) private var model
    let section: MonthSection

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if section.startsYear {
                YearTitle(year: section.key.year)
                    .padding(.top, 14)
            }
            HStack(spacing: 10) {
                Button {
                    model.toggleDateFilter(for: section.key)
                } label: {
                    HStack(spacing: 6) {
                        Text(section.startsYear || model.groupBy == .day || model.groupBy == .month
                             ? section.key.shortTitle : section.key.title)
                            .font(model.groupBy == .year ? .title2.bold() : .headline)
                        if model.groupBy != .year && !section.key.isUnknown {
                            Text(String(section.key.year)).font(.headline).foregroundStyle(.secondary)
                        }
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Show only \(section.key.title) (click again for all dates)")
                Text("\(section.items.count.formatted()) · \(Format.bytes(section.bytes))")
                    .font(.callout).foregroundStyle(.secondary).monospacedDigit()
                Spacer()
                let all = model.isFullySelected(section.items)
                Button {
                    model.toggleSelection(of: section.items)
                } label: {
                    Label(all ? "Deselect" : "Select", systemImage: all ? "checkmark.circle.fill" : "checkmark.circle")
                }
                .controlSize(.small)
                .help(all ? "Deselect \(section.key.title)" : "Select every photo and video in \(section.key.title)")
                GroupActionsMenu(items: section.items, title: section.key.title)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 7)
            .background(.bar, in: RoundedRectangle(cornerRadius: 9, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 9, style: .continuous).strokeBorder(.separator))
        }
        .padding(.top, 4)
        .padding(.bottom, 2)
    }
}

private struct YearTitle: View {
    @Environment(AppModel.self) private var model
    let year: Int

    var body: some View {
        let items = model.items(inYear: year)
        let all = model.isFullySelected(items)
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text(year == 0 ? "Unknown date" : String(year))
                .font(.system(size: 26, weight: .bold, design: .rounded))
            Text("\(items.count.formatted()) items · \(Format.bytes(model.bytes(inYear: year)))")
                .foregroundStyle(.secondary).monospacedDigit()
            Spacer()
            Button(all ? "Deselect Year" : "Select Year") { model.toggleSelection(of: items) }
                .controlSize(.small)
                .help("Select every photo and video shown for \(year == 0 ? "unknown dates" : String(year))")
            GroupActionsMenu(items: items, title: year == 0 ? "Unknown date" : String(year))
        }
    }
}

/// "…" menu for a month or year: copy the whole group in one click.
struct GroupActionsMenu: View {
    @Environment(AppModel.self) private var model
    let items: [CompareItem]
    let title: String

    var body: some View {
        let toDisk = items.filter(\.canCopyToDisk).count
        let toPhotos = items.filter(\.canImportToPhotos).count
        Menu {
            Button("Copy \(toDisk.formatted()) to SSD") { model.copyToDisk(items) }
                .disabled(toDisk == 0)
            Button("Add \(toPhotos.formatted()) to Photos") { model.importToPhotos(items) }
                .disabled(toPhotos == 0)
            Button("Copy \(items.count.formatted()) to iPhone (AirDrop)…") { model.copyToIPhone(items) }
            Divider()
            Button("Delete \(items.count.formatted())…", role: .destructive) { model.requestDelete(items) }
        } label: {
            Image(systemName: "ellipsis.circle")
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .disabled(model.activity != nil)
        .help("Copy or delete everything in \(title)")
    }
}

struct ThumbnailCell: View {
    let item: CompareItem
    let size: Double
    let isSelected: Bool
    @State private var image: NSImage?

    var selectMode = false
    var copies = 0

    init(item: CompareItem, size: Double, isSelected: Bool, selectMode: Bool = false, copies: Int = 0) {
        self.item = item
        self.size = size
        self.isSelected = isSelected
        self.selectMode = selectMode
        self.copies = copies
        _image = State(initialValue: ThumbnailLoader.cached(for: item, pixelSize: size * 2))
    }

    private var pixelBucket: Int { ThumbnailLoader.bucket(size * 2) }

    var body: some View {
        VStack(spacing: 6) {
            Color.clear
                .aspectRatio(1, contentMode: .fit)
                .overlay {
                    if let image {
                        Image(nsImage: image)
                            .resizable()
                            .scaledToFill()
                    } else {
                        Rectangle().fill(.quaternary)
                            .overlay { ProgressView().controlSize(.small) }
                    }
                }
                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                .overlay(alignment: .topTrailing) {
                    StatusBadge(status: item.status).padding(6)
                }
                .overlay(alignment: .topLeading) {
                    if selectMode { SelectCheck(isSelected: isSelected).padding(6) }
                }
                .overlay(alignment: .bottomLeading) {
                    if item.isVideo {
                        Label(Media.duration(item.duration).isEmpty ? "Video" : Media.duration(item.duration),
                              systemImage: "play.fill")
                            .font(.system(size: 10, weight: .bold)).monospacedDigit()
                            .foregroundStyle(.white)
                            .padding(.horizontal, 6).padding(.vertical, 3)
                            .background(.black.opacity(0.55), in: Capsule())
                            .padding(6)
                    } else if item.photo?.isFavorite == true {
                        Image(systemName: "heart.fill")
                            .font(.caption)
                            .foregroundStyle(.white)
                            .shadow(radius: 2)
                            .padding(8)
                    }
                }
                .overlay(alignment: .bottomTrailing) {
                    if copies > 1 {
                        Label("\(copies)", systemImage: "square.on.square.fill")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundStyle(.black)
                            .padding(.horizontal, 6).padding(.vertical, 3)
                            .background(.yellow, in: Capsule())
                            .shadow(color: .black.opacity(0.25), radius: 2, y: 1)
                            .padding(6)
                            .help("This photo exists \(copies) times")
                    }
                }
                .overlay {
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .strokeBorder(isSelected ? Color.accentColor : Color.primary.opacity(0.08),
                                      lineWidth: isSelected ? 3 : 1)
                }
                .shadow(color: .black.opacity(isSelected ? 0.18 : 0.06), radius: isSelected ? 6 : 2, y: 1)

            VStack(spacing: 1) {
                Text(item.name)
                    .font(.caption)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .foregroundStyle(isSelected ? .primary : .secondary)
                if size >= 120, item.byteSize > 0 {
                    Text(Format.bytes(item.byteSize))
                        .font(.caption2)
                        .monospacedDigit()
                        .foregroundStyle(.tertiary)
                }
            }
            .padding(.horizontal, 4)
        }
        .contentShape(Rectangle())
        .task(id: "\(item.id)|\(pixelBucket)") {
            if let loaded = await ThumbnailLoader.image(for: item, pixelSize: size * 2) {
                image = loaded
            }
        }
    }
}

struct StatusBadge: View {
    let status: MatchStatus

    var body: some View {
        let (icon, color, help): (String, Color, String) = switch status {
        case .both: ("checkmark", .green, "In Photos and on the SSD")
        case .photosOnly: ("photo.fill", .blue, "Only in Photos")
        case .diskOnly: ("externaldrive.fill", .purple, "Only on the SSD")
        }
        Image(systemName: icon)
            .font(.system(size: 10, weight: .bold))
            .foregroundStyle(.white)
            .frame(width: 22, height: 22)
            .background(color.gradient, in: Circle())
            .overlay(Circle().strokeBorder(.white.opacity(0.85), lineWidth: 1.5))
            .shadow(color: .black.opacity(0.25), radius: 2, y: 1)
            .help(help)
    }
}

struct StatusPill: View {
    let status: MatchStatus

    var body: some View {
        let f = status.filter
        Label(f.title, systemImage: f.systemImage)
            .font(.caption.weight(.semibold))
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .foregroundStyle(f.tint)
            .background(f.tint.opacity(0.14), in: Capsule())
    }
}

struct ItemContextMenu: View {
    @Environment(AppModel.self) private var model
    let item: CompareItem

    var body: some View {
        let targets = model.targets(for: item)
        let copyable = targets.filter(\.canCopyToDisk).count
        let importable = targets.filter(\.canImportToPhotos).count

        Button("Open Viewer") { model.openViewer(item.id) }
        Divider()
        Button(copyable > 1 ? "Copy \(copyable) to SSD" : "Copy to SSD") { model.copyToDisk(targets) }
            .disabled(copyable == 0)
        Button(importable > 1 ? "Add \(importable) to Photos" : "Add to Photos") { model.importToPhotos(targets) }
            .disabled(importable == 0)
        Button(targets.count > 1 ? "Copy \(targets.count) to iPhone (AirDrop)…" : "Copy to iPhone (AirDrop)…") {
            model.copyToIPhone(targets)
        }
        Divider()
        if item.file != nil {
            Button("Reveal in Finder") { model.reveal(targets) }
            Button("Open with Default App") {
                if let url = item.file?.url { NSWorkspace.shared.open(url) }
            }
        }
        Button("Copy File Name") {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(item.name, forType: .string)
        }
        Divider()
        Button(targets.count > 1 ? "Delete \(targets.count)…" : "Delete…", role: .destructive) {
            model.requestDelete(targets)
        }
    }
}

/// Round checkbox shown on thumbnails while Select Mode is on.
struct SelectCheck: View {
    let isSelected: Bool

    var body: some View {
        ZStack {
            Circle()
                .fill(isSelected ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.black.opacity(0.25)))
            Circle().strokeBorder(.white, lineWidth: 2)
            if isSelected {
                Image(systemName: "checkmark")
                    .font(.system(size: 11, weight: .heavy))
                    .foregroundStyle(.white)
            }
        }
        .frame(width: 24, height: 24)
        .shadow(color: .black.opacity(0.3), radius: 2, y: 1)
        .animation(.snappy(duration: 0.15), value: isSelected)
    }
}
