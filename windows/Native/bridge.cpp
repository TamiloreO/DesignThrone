// Compile this translation unit instead of core/src/c_api.cpp. It intentionally
// includes that implementation to access its private project handle.
#include "../../core/src/c_api.cpp"
#include <limits>

namespace {
thread_local std::string bridgeJson;

// Geometry and opaque desktop settings must share one history entry. Never
// mutate the live document while composing a multi-stage operation.
int32_t applyStyled(vxe_project* project, vx::EditResult edit, uint64_t left,
                    const char* leftSettings, const char* rightSettings,
                    uint64_t* outRight) {
    if (!edit.ok()) return statusOf(edit.error);
    std::string a, b;
    if (!readSettings(leftSettings, a) ||
        (rightSettings && !readSettings(rightSettings, b))) return VXE_INVALID_ARGUMENT;
    auto* sequence = vx::findSequence(edit.project, kSequence);
    auto* track = sequence ? vx::findTrack(*sequence, kVideoTrack) : nullptr;
    if (!track) return VXE_UNKNOWN_TRACK;
    bool foundLeft = false, foundRight = !rightSettings;
    for (auto& clip : track->clips) {
        if (clip.id == left) { clip.settings = a; foundLeft = true; }
        if (rightSettings && clip.id == edit.insertedClip) { clip.settings = b; foundRight = true; }
    }
    if (!foundLeft || !foundRight) return VXE_UNKNOWN_CLIP;
    if (!vx::validate(edit.project).ok()) return VXE_VALIDATION_FAILED;
    return apply(project->document, std::move(edit), outRight);
}
}

extern "C" {
int32_t vxe_trim_styled(vxe_project* project, uint64_t id, double delta,
                        int32_t start, const char* settings) {
    if (!project || !validSeconds(delta)) return VXE_INVALID_ARGUMENT;
    try {
        auto edit = start ? vx::trimStart(project->document.project(), kSequence, kVideoTrack,
                                         id, vx::Time::fromSecondsDouble(delta), true)
                          : vx::trimEnd(project->document.project(), kSequence, kVideoTrack,
                                       id, vx::Time::fromSecondsDouble(delta), true);
        return applyStyled(project, std::move(edit), id, settings, nullptr, nullptr);
    } catch (const std::exception& e) { setLastError(e.what()); return VXE_VALIDATION_FAILED; }
    catch (...) { return VXE_VALIDATION_FAILED; }
}

int32_t vxe_split_styled(vxe_project* project, uint64_t id, double at,
                         const char* left, const char* right, uint64_t* outRight) {
    if (outRight) *outRight = 0;
    if (!project || !validSeconds(at) || !right) return VXE_INVALID_ARGUMENT;
    try {
        if (project->document.project().nextId >= static_cast<uint64_t>(INT64_MAX - 1))
            return VXE_INVALID_RANGE;
        return applyStyled(project, vx::splitClip(project->document.project(), kSequence,
                           kVideoTrack, id, vx::Time::fromSecondsDouble(at)),
                           id, left, right, outRight);
    } catch (const std::exception& e) { setLastError(e.what()); return VXE_VALIDATION_FAILED; }
    catch (...) { return VXE_VALIDATION_FAILED; }
}

// Cut strictly inside one selected clip. Two pure edits, one commit; the
// original ID remains on the left, and the new ID identifies the right tail.
int32_t vxe_cut_range(vxe_project* project, uint64_t id, double from, double to,
                      double frameSeconds, const char* left, const char* right,
                      uint64_t* outRight) {
    if (outRight) *outRight = 0;
    if (!project || !validSeconds(from) || !validSeconds(to) ||
        !std::isfinite(frameSeconds) || frameSeconds <= 0 || !right) return VXE_INVALID_ARGUMENT;
    try {
        const auto& original = project->document.project();
        const auto* track = videoTrackOf(original);
        if (!track) return VXE_UNKNOWN_TRACK;
        const vx::Clip* target = nullptr;
        for (const auto& clip : track->clips) if (clip.id == id) { target = &clip; break; }
        if (!target) return VXE_UNKNOWN_CLIP;
        const auto a = vx::Time::fromSecondsDouble(from), b = vx::Time::fromSecondsDouble(to);
        if (a <= target->start || b >= target->end() || b <= a ||
            original.nextId >= static_cast<uint64_t>(INT64_MAX - 1)) return VXE_INVALID_RANGE;
        auto split = vx::splitClip(original, kSequence, kVideoTrack, id, a);
        if (!split.ok()) return statusOf(split.error);
        const auto rightId = split.insertedClip;
        // Use the representable split boundary (source ticks can round it).
        auto* parts = vx::findTrack(*vx::findSequence(split.project, kSequence), kVideoTrack);
        vx::Time rightStart;
        for (const auto& clip : parts->clips) if (clip.id == rightId) rightStart = clip.start;
        auto cut = vx::trimStart(split.project, kSequence, kVideoTrack, rightId, b - rightStart, true);
        if (!cut.ok()) return statusOf(cut.error);
        parts = vx::findTrack(*vx::findSequence(cut.project, kSequence), kVideoTrack);
        const auto frame = vx::Time::fromSecondsDouble(frameSeconds);
        for (const auto& clip : parts->clips)
            if ((clip.id == id || clip.id == rightId) && clip.duration() < frame)
                return VXE_INVALID_RANGE;
        cut.insertedClip = rightId;
        return applyStyled(project, std::move(cut), id, left, right, outRight);
    } catch (const std::exception& e) { setLastError(e.what()); return VXE_VALIDATION_FAILED; }
    catch (...) { return VXE_VALIDATION_FAILED; }
}

// Borrowed UTF-8 text, valid until the next call on this thread.
const char* vxe_save_json(const vxe_project* project) {
    try {
        if (!project) { setLastError("Project handle is null"); return nullptr; }
        if (!vx::validate(project->document.project()).ok()) {
            setLastError("Cannot serialize an invalid project"); return nullptr;
        }
        bridgeJson = vx::toJson(project->document.project());
        setLastError("");
        return bridgeJson.c_str();
    } catch (const std::exception& e) { setLastError(e.what()); return nullptr; }
    catch (...) { setLastError("Could not serialize project"); return nullptr; }
}

int32_t vxe_load_json(vxe_project* project, const char* json) {
    try {
        if (!project || !json) { setLastError("Project or JSON is null"); return VXE_INVALID_ARGUMENT; }
        auto parsed = vx::parseProjectJson(json);
        if (!parsed.ok) { setLastError(parsed.error); return VXE_VALIDATION_FAILED; }
        // The desktop adapter supports exactly the C ABI's sequence and tracks.
        const auto& p = parsed.project;
        if (p.sequences.size() != 1 || p.sequences[0].id != kSequence ||
            p.sequences[0].tracks.size() != 2 || !p.media.empty()) {
            setLastError("Unsupported desktop project layout"); return VXE_VALIDATION_FAILED;
        }
        const auto* video = vx::findTrack(p.sequences[0], kVideoTrack);
        const auto* audio = vx::findTrack(p.sequences[0], kAudioTrack);
        if (!video || !audio || video->kind != vx::TrackKind::Video ||
            audio->kind != vx::TrackKind::Audio || !audio->clips.empty()) {
            setLastError("Unsupported desktop tracks"); return VXE_VALIDATION_FAILED;
        }
        if (p.nextId >= static_cast<uint64_t>(INT64_MAX)) {
            setLastError("Project ID space exhausted"); return VXE_VALIDATION_FAILED;
        }
        for (const auto& clip : video->clips) {
            if (!clip.media || clip.media >= static_cast<uint64_t>(INT64_MAX) ||
                clip.id <= kAudioTrack || !clip.enabled ||
                !vx::supportedSpeed(clip.speedNumerator, clip.speedDenominator)) {
                setLastError("Invalid desktop clip ID, media ID, enabled state, or speed");
                return VXE_VALIDATION_FAILED;
            }
        }
        // No mutation or history reset occurs until all native checks pass.
        project->document = vx::Document(std::move(parsed.project));
        setLastError("");
        return VXE_OK;
    } catch (const std::exception& e) { setLastError(e.what()); return VXE_VALIDATION_FAILED; }
    catch (...) { setLastError("Could not parse project"); return VXE_VALIDATION_FAILED; }
}
}
