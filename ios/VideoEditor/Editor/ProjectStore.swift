import Foundation

struct ProjectEntry: Codable, Identifiable, Equatable {
    let id: String
    var name: String

    init(id: String = UUID().uuidString, name: String) {
        self.id = id
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        self.name = trimmed.isEmpty ? "Untitled" : String(trimmed.prefix(60))
    }
}

struct ProjectLibrary: Codable {
    var projects = [ProjectEntry(id: "current", name: "My first edit")]
    var active = "current"

    var current: ProjectEntry { projects.first { $0.id == active } ?? projects[0] }

    mutating func activate(_ project: ProjectEntry) {
        projects.removeAll { $0.id == project.id }
        projects.insert(project, at: 0)
        active = project.id
    }
}

/// Names never enter paths. The old single-project manifest stays in place.
struct ProjectStore {
    let directory: URL
    init(directory: URL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Projects", isDirectory: true)) {
        self.directory = directory
    }

    private var index: URL { directory.appendingPathComponent("library.json") }
    func url(_ entry: ProjectEntry) -> URL { directory.appendingPathComponent(entry.id + ".vxproj") }

    func library() throws -> ProjectLibrary {
        guard FileManager.default.fileExists(atPath: index.path) else { return ProjectLibrary() }
        let value = try JSONDecoder().decode(ProjectLibrary.self, from: Data(contentsOf: index))
        guard value.projects.contains(where: { $0.id == value.active }),
              value.projects.allSatisfy({ $0.id == "current" || UUID(uuidString: $0.id) != nil }),
              Set(value.projects.map(\.id)).count == value.projects.count else { throw SettingsError.unreadable }
        return value
    }

    func update(_ value: ProjectLibrary) throws {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try JSONEncoder().encode(value).write(to: index, options: .atomic)
    }

    func save(_ engine: Engine, as entry: ProjectEntry) throws {
        let fm = FileManager.default
        try fm.createDirectory(at: directory, withIntermediateDirectories: true)
        let temporary = directory.appendingPathComponent(UUID().uuidString + ".tmp")
        defer { try? fm.removeItem(at: temporary) }
        try engine.save(to: temporary)
        try Data(contentsOf: temporary).write(to: url(entry), options: .atomic)
    }

    func open(_ entry: ProjectEntry) throws -> Engine {
        let engine = Engine()
        if entry.id == "current", !FileManager.default.fileExists(atPath: index.path),
           !FileManager.default.fileExists(atPath: url(entry).path) {
            try save(engine, as: entry)
        } else {
            try engine.load(from: url(entry))
        }
        return engine
    }
}
