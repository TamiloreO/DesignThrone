/* Smoke test for the C ABI, compiled as C11 rather than C++ so that a C host
 * (the Swift bridging header, or a future C# / Rust front end) is proven to link
 * and behave. The exhaustive editing tests live in core_tests.cpp. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

#include "vx/c_api.h"

static int g_failures = 0;

#define CHECK(condition)                                                       \
    do {                                                                       \
        if (!(condition)) {                                                    \
            printf("  FAIL %s:%d: %s\n", __FILE__, __LINE__, #condition);      \
            ++g_failures;                                                      \
        }                                                                      \
    } while (0)


static void test_configuration_and_neighbors(void) {
    vxe_project* p = vxe_project_create();
    uint64_t a = 0, b = 0, copy = 0;
    vxe_clip clips[8];
    CHECK(vxe_append(p, 7, 2, 8, &a) == VXE_OK);
    CHECK(vxe_insert(p, 7, 8, 0, 3, &b) == VXE_OK);
    CHECK(vxe_configure_clip(p, a, 1, 2, "Y2xpcA==") == VXE_OK);
    CHECK(vxe_copy_clips(p, clips, 8) == 2);
    CHECK(clips[0].duration == 12 && clips[1].start == 14);
    CHECK(strcmp(vxe_clip_settings(p, a), "Y2xpcA==") == 0);
    CHECK(vxe_undo(p) == VXE_OK);
    CHECK(strcmp(vxe_clip_settings(p, a), "") == 0);
    CHECK(vxe_copy_clips(p, clips, 8) == 2);
    CHECK(clips[0].speed == 1 && clips[1].start == 8);
    CHECK(vxe_redo(p) == VXE_OK);
    CHECK(vxe_configure_clip(p, a, 0, 1, "") == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_clip(p, a, 4, 5, "") == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_clip(p, a, 1, 1, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_clip(p, a, 1, 1, "\xff") == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_clip(p, 999, 1, 1, "") == VXE_UNKNOWN_CLIP);
    CHECK(strcmp(vxe_clip_settings(p, a), "Y2xpcA==") == 0);
    CHECK(vxe_duplicate(p, a, &copy) == VXE_OK);
    CHECK(copy != a && copy != b);
    CHECK(strcmp(vxe_clip_settings(p, copy), "Y2xpcA==") == 0);
    CHECK(vxe_copy_clips(p, clips, 8) == 3);
    CHECK(clips[1].start == 12 && clips[2].start == 26);
    CHECK(vxe_undo(p) == VXE_OK);
    CHECK(vxe_clip_settings(p, copy) == NULL);
    CHECK(vxe_redo(p) == VXE_OK);
    CHECK(vxe_reorder(p, copy, 1) == VXE_OK);
    CHECK(vxe_copy_clips(p, clips, 8) == 3);
    CHECK(clips[1].id == b && clips[1].start == 12);
    CHECK(clips[2].id == copy && clips[2].start == 17);
    CHECK(vxe_reorder(p, copy, -1) == VXE_OK);
    CHECK(vxe_reorder(p, a, -1) == VXE_INVALID_RANGE);
    CHECK(vxe_reorder(p, a, 0) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_reorder(p, 999, 1) == VXE_UNKNOWN_CLIP);
    copy = 12345;
    CHECK(vxe_duplicate(p, 999, &copy) == VXE_UNKNOWN_CLIP);
    CHECK(copy == 12345);
    CHECK(vxe_configure_project(p, "cmVuZGVy") == VXE_OK);
    CHECK(strcmp(vxe_project_settings(p), "cmVuZGVy") == 0);
    CHECK(vxe_undo(p) == VXE_OK);
    CHECK(strcmp(vxe_project_settings(p), "") == 0);
    CHECK(vxe_configure_project(p, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_can_redo(p) == 1); /* Invalid edits preserve redo history. */
    CHECK(vxe_redo(p) == VXE_OK);
    {
        const char* path = "vx_settings_smoke.vxproj";
        vxe_project* reopened = vxe_project_create();
        CHECK(vxe_save(p, path) == VXE_OK);
        CHECK(vxe_load(reopened, path) == VXE_OK);
        CHECK(strcmp(vxe_project_settings(reopened), "cmVuZGVy") == 0);
        CHECK(strcmp(vxe_clip_settings(reopened, a), "Y2xpcA==") == 0);
        CHECK(vxe_copy_clips(reopened, clips, 8) == 3);
        CHECK(clips[0].speed == 0.5);
        CHECK(vxe_can_undo(reopened) == 0);
        vxe_project_destroy(reopened);
        remove(path);
    }
    CHECK(vxe_trim_start(p, a, -10, 1) == VXE_OK); /* Anchor at zero, clamp at source zero. */
    CHECK(vxe_copy_clips(p, clips, 8) == 3);
    CHECK(clips[0].start == 0 && clips[0].source_in == 0 && clips[0].duration == 16);
    CHECK(vxe_append(p, 7, NAN, 3, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_insert(p, 7, INFINITY, 0, 3, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_trim_end(p, a, NAN, 1) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_move(p, a, 1e100) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_split(p, a, INFINITY, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_clip_settings(NULL, a) == NULL);
    CHECK(vxe_project_settings(NULL) == NULL);
    CHECK(vxe_duplicate(NULL, a, NULL) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_reorder(NULL, a, 1) == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_project(NULL, "") == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_clip(NULL, a, 1, 1, "") == VXE_INVALID_ARGUMENT);
    CHECK(vxe_configure_project(p, "") == VXE_OK);
    CHECK(strcmp(vxe_project_settings(p), "") == 0);
    vxe_project_reset(p);
    CHECK(strcmp(vxe_project_settings(p), "") == 0);
    vxe_project_destroy(p);
}

int main(void) {
    test_configuration_and_neighbors();
    vxe_project* project = vxe_project_create();
    CHECK(project != NULL);
    CHECK(vxe_clip_count(project) == 0);
    CHECK(vxe_duration(project) == 0.0);
    CHECK(vxe_can_undo(project) == 0);

    uint64_t first = 0;
    CHECK(vxe_append(project, 7, 0.0, 10.0, &first) == VXE_OK);
    CHECK(first != 0);
    CHECK(vxe_clip_count(project) == 1);
    CHECK(vxe_duration(project) == 10.0);

    uint64_t second = 0;
    CHECK(vxe_append(project, 7, 0.0, 5.0, &second) == VXE_OK);
    CHECK(vxe_clip_count(project) == 2);
    CHECK(vxe_duration(project) == 15.0);

    vxe_clip clips[4];
    CHECK(vxe_copy_clips(project, clips, 4) == 2);
    CHECK(clips[0].id == first);
    CHECK(clips[0].start == 0.0);
    CHECK(clips[0].duration == 10.0);
    CHECK(clips[0].media == 7);
    CHECK(clips[0].speed == 1.0);
    CHECK(clips[1].id == second);
    CHECK(clips[1].start == 10.0);

    /* Trimming the head with ripple keeps the clips adjacent. */
    CHECK(vxe_trim_start(project, first, 2.0, 1) == VXE_OK);
    CHECK(vxe_copy_clips(project, clips, 4) == 2);
    CHECK(clips[0].duration == 8.0);
    CHECK(clips[1].start == 8.0);

    /* Trimming the tail shortens the clip without moving it. */
    CHECK(vxe_trim_end(project, first, -3.0, 1) == VXE_OK);
    CHECK(vxe_copy_clips(project, clips, 4) == 2);
    CHECK(clips[0].duration == 5.0);
    CHECK(clips[1].start == 5.0);

    /* Splitting adds a clip and the halves stay adjacent. */
    uint64_t right = 0;
    CHECK(vxe_split(project, first, 2.0, &right) == VXE_OK);
    CHECK(right != 0);
    CHECK(vxe_clip_count(project) == 3);
    CHECK(vxe_copy_clips(project, clips, 4) == 3);
    CHECK(clips[0].duration == 2.0);
    CHECK(clips[1].start == 2.0);
    CHECK(clips[1].id == right);
    CHECK(clips[1].duration == 3.0);

    /* Undo restores the pre-split state, redo puts it back. */
    CHECK(vxe_can_undo(project) == 1);
    CHECK(vxe_undo(project) == VXE_OK);
    CHECK(vxe_clip_count(project) == 2);
    CHECK(vxe_can_redo(project) == 1);
    CHECK(vxe_redo(project) == VXE_OK);
    CHECK(vxe_clip_count(project) == 3);

    /* Errors are reported, not applied. */
    CHECK(vxe_trim_end(project, first, -100.0, 0) == VXE_EMPTY_CLIP);
    CHECK(vxe_trim_start(project, 999999, 1.0, 0) == VXE_UNKNOWN_CLIP);
    /* Moving the head clip onto its neighbour is refused, not clamped. */
    CHECK(vxe_move(project, first, 3.0) == VXE_OVERLAP);
    CHECK(vxe_move(project, first, 100.0) == VXE_OK);
    CHECK(vxe_move(project, first, 0.0) == VXE_OK);
    CHECK(vxe_append(project, 7, 5.0, 5.0, NULL) == VXE_INVALID_RANGE);
    CHECK(vxe_clip_count(project) == 3);
    CHECK(vxe_copy_clips(project, NULL, 4) == -1);
    CHECK(vxe_copy_clips(project, clips, 1) == 1);
    CHECK(vxe_status_string(VXE_EMPTY_CLIP) != NULL);

    /* Removing with ripple closes the gap. */
    CHECK(vxe_remove(project, right, 1) == VXE_OK);
    CHECK(vxe_clip_count(project) == 2);
    CHECK(vxe_copy_clips(project, clips, 4) == 2);
    CHECK(clips[1].start == 2.0);

    /* Project files round trip through the same boundary the app uses. */
    {
        /* Relative to the working directory CTest runs in. A hardcoded /tmp
         * does not exist on Windows, which turned this into a failed save
         * rather than a test of the file format. */
        const char* path = "vx_smoke.vxproj";
        vxe_project* reopened = vxe_project_create();

        CHECK(vxe_save(project, path) == VXE_OK);
        if (vxe_load(reopened, path) != VXE_OK) {
            printf("  FAIL %s:%d: vxe_load said: %s\n", __FILE__, __LINE__, vxe_last_error());
            ++g_failures;
        } else {
            CHECK(vxe_clip_count(reopened) == vxe_clip_count(project));
            CHECK(vxe_duration(reopened) == vxe_duration(project));
        }

        CHECK(vxe_load(reopened, "vx_smoke_missing.vxproj") != VXE_OK);
        CHECK(vxe_last_error()[0] != '\0');
        CHECK(vxe_save(NULL, path) == VXE_INVALID_ARGUMENT);

        vxe_project_destroy(reopened);
        remove(path);
    }

    vxe_project_reset(project);
    CHECK(vxe_clip_count(project) == 0);
    CHECK(vxe_can_undo(project) == 0);

    vxe_project_destroy(project);

    printf("%s C ABI smoke test\n", g_failures == 0 ? "PASS" : "FAIL");
    return g_failures == 0 ? 0 : 1;
}
