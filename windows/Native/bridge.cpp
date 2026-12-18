// Compile this translation unit instead of core/src/c_api.cpp. It intentionally
// includes that implementation to access its private project handle.
#include "../../core/src/c_api.cpp"
#include <limits>

namespace {
thread_local std::string bridgeJson;
}

extern "C" {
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
