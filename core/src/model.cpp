#include "vx/model.hpp"

#include <algorithm>
#include <unordered_set>
#include <limits>

namespace vx {

bool validSettings(const std::string& text) {
    if (text.size() > kMaxSettingsBytes) return false;
    std::size_t i = 0;
    while (i < text.size()) {
        auto c = static_cast<unsigned char>(text[i++]);
        if (c == 0) return false;
        if (c < 0x80) continue;
        unsigned code = 0, count = 0, minimum = 0;
        if (c >= 0xc2 && c <= 0xdf) { code = c & 0x1f; count = 1; minimum = 0x80; }
        else if (c >= 0xe0 && c <= 0xef) { code = c & 0x0f; count = 2; minimum = 0x800; }
        else if (c >= 0xf0 && c <= 0xf4) { code = c & 7; count = 3; minimum = 0x10000; }
        else return false;
        if (count > text.size() - i) return false;
        while (count--) {
            c = static_cast<unsigned char>(text[i++]);
            if ((c & 0xc0) != 0x80) return false;
            code = (code << 6) | (c & 0x3f);
        }
        if (code < minimum || code > 0x10ffff || (code >= 0xd800 && code <= 0xdfff)) return false;
    }
    return true;
}

bool supportedSpeed(std::int32_t n, std::int32_t d) {
    if (n <= 0 || d <= 0) return false;
    constexpr std::int32_t choices[][2] = {{1,4},{1,2},{3,4},{1,1},{5,4},{3,2},{2,1},{3,1},{4,1}};
    for (const auto& choice : choices)
        if (static_cast<std::int64_t>(n) * choice[1] == static_cast<std::int64_t>(d) * choice[0]) return true;
    return false;
}

const char* toString(ValidationError error) {
    switch (error) {
        case ValidationError::InvalidSettings: return "invalid settings";
        case ValidationError::None: return "none";
        case ValidationError::OverlappingClips: return "overlapping clips";
        case ValidationError::UnsortedClips: return "unsorted clips";
        case ValidationError::NegativeDuration: return "negative duration";
        case ValidationError::EmptySourceRange: return "empty source range";
        case ValidationError::InvalidSpeed: return "invalid speed";
        case ValidationError::DuplicateClipId: return "duplicate clip id";
        case ValidationError::InvalidSequenceSettings: return "invalid sequence settings";
        case ValidationError::UnknownTrack: return "unknown track";
        case ValidationError::UnknownClip: return "unknown clip";
    }
    return "unknown";
}

ValidationResult validate(const Sequence& sequence) {
    ValidationResult result;

    if (sequence.width <= 0 || sequence.height <= 0 || !sequence.frameRate.isValid()) {
        result.error = ValidationError::InvalidSequenceSettings;
        return result;
    }

    std::unordered_set<ClipId> seenIds;

    for (std::size_t t = 0; t < sequence.tracks.size(); ++t) {
        const auto& track = sequence.tracks[t];
        Time previousEnd = Time::zero();
        bool first = true;

        for (std::size_t c = 0; c < track.clips.size(); ++c) {
            const auto& clip = track.clips[c];

            if (clip.speedNumerator <= 0 || clip.speedDenominator <= 0) {
                result.error = ValidationError::InvalidSpeed;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }
            if (!validSettings(clip.settings)) {
                return {ValidationError::InvalidSettings, t, c};
            }
            if (clip.sourceIn.isNegative() || clip.sourceOut <= clip.sourceIn) {
                result.error = ValidationError::EmptySourceRange;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }
            if (clip.duration().isNegative() || clip.duration().isZero()) {
                result.error = ValidationError::NegativeDuration;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }
            if (clip.start.isNegative()) {
                result.error = ValidationError::NegativeDuration;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }
            if (clip.end().ns == INT64_MAX || clip.sourceOut.ns == INT64_MAX ||
                clip.duration().ns > INT64_MAX - clip.start.ns ||
                mulDiv(clip.sourceDuration().ns, clip.speedDenominator, clip.speedNumerator) == INT64_MAX) {
                return {ValidationError::NegativeDuration, t, c};
            }
            if (!seenIds.insert(clip.id).second) {
                result.error = ValidationError::DuplicateClipId;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }
            if (!first && clip.start < previousEnd) {
                // Distinguishes the two failure modes so callers get a useful message.
                result.error = (clip.start < track.clips[c - 1].start)
                                   ? ValidationError::UnsortedClips
                                   : ValidationError::OverlappingClips;
                result.trackIndex = t;
                result.clipIndex = c;
                return result;
            }

            previousEnd = clip.end();
            first = false;
        }
    }

    return result;
}

ValidationResult validate(const Project& project) {
    if (!validSettings(project.settings)) return {ValidationError::InvalidSettings};
    for (const auto& sequence : project.sequences) {
        const auto result = validate(sequence);
        if (!result.ok()) return result;
    }
    return ValidationResult{};
}

Document::Document(Project project) : project_(std::move(project)) {}

void Document::commit(Project next) {
    undo_.push_back(project_);
    if (undo_.size() > kMaxHistory) {
        undo_.erase(undo_.begin());
    }
    redo_.clear();
    project_ = std::move(next);
}

bool Document::undo() {
    if (undo_.empty()) return false;
    redo_.push_back(project_);
    project_ = std::move(undo_.back());
    undo_.pop_back();
    return true;
}

bool Document::redo() {
    if (redo_.empty()) return false;
    undo_.push_back(project_);
    project_ = std::move(redo_.back());
    redo_.pop_back();
    return true;
}

void Document::clearHistory() {
    undo_.clear();
    redo_.clear();
}

}  // namespace vx
