// Host test of fw/main/reset_lines.h (no ESP-IDF, no board):
//   cc -Wall -Wextra -Werror -o /tmp/t fw/test/test_reset_lines.c && /tmp/t
#include "../main/reset_lines.h"

#include <stdio.h>

typedef struct { int at_ms; bool dtr, rts; } step_t;

static int s_failed;

// Run the steps from a fresh attach; return the last action that is not NONE.
static reset_lines_action_t run(const step_t *st, int n)
{
    reset_lines_t s = {0};
    reset_lines_action_t last = RESET_LINES_NONE;
    for (int i = 0; i < n; i++) {
        int held = 0;
        reset_lines_action_t a = reset_lines_update(&s, st[i].dtr, st[i].rts, st[i].at_ms * 1000LL, &held);
        if (a == RESET_LINES_RESTART || a == RESET_LINES_DOWNLOAD) return a;    // the board restarts here
        if (a != RESET_LINES_NONE) last = a;
    }
    return last;
}

#define CHECK(name, want, ...) do {                                             \
        const step_t st[] = { __VA_ARGS__ };                                    \
        reset_lines_action_t got = run(st, (int)(sizeof(st) / sizeof(st[0])));  \
        printf("%s %s\n", got == (want) ? "ok  " : "FAIL", name);               \
        if (got != (want)) s_failed++;                                          \
    } while (0)

int main(void)
{
    // {ms since attach, DTR, RTS}
    // Port opens: never a reset
    CHECK(".NET Open() long after plug-in", RESET_LINES_IGNORED, {0, 0, 1}, {5000, 0, 1}, {5002, 0, 0});
    CHECK(".NET Open() long after plug-in, RTS change only", RESET_LINES_IGNORED, {0, 0, 1}, {5000, 0, 0});
    CHECK(".NET Open() 100 ms after plug-in", RESET_LINES_IGNORED, {0, 0, 1}, {100, 0, 1}, {102, 0, 0});
    CHECK(".NET Open() 100 ms after plug-in, RTS change only", RESET_LINES_IGNORED, {0, 0, 1}, {100, 0, 0});
    CHECK("mode rts=on, then .NET Open() 150 ms later", RESET_LINES_IGNORED,
          {0, 0, 1}, {1000, 0, 0}, {2000, 0, 1}, {2150, 0, 1}, {2152, 0, 0});
    CHECK("Linux cdc_acm open, pyserial drops DTR then RTS", RESET_LINES_IGNORED, {0, 1, 1}, {3, 0, 1}, {5, 0, 0});
    CHECK("opened with DTR+RTS on, closed (DTR off), reopened later", RESET_LINES_IGNORED,
          {0, 0, 1}, {1000, 1, 1}, {4000, 0, 1}, {9000, 0, 0});
    CHECK("lines stay off", RESET_LINES_NONE, {0, 0, 0}, {10, 0, 0});

    // Deliberate resets, as sent by the tools in this repo and by esptool
    CHECK("RebootBridgeAsync after an open", RESET_LINES_RESTART,
          {0, 0, 1}, {1000, 0, 0}, {3000, 0, 1}, {3001, 0, 1}, {3101, 0, 0}, {3102, 0, 0});
    CHECK("Request-S2Download after an open", RESET_LINES_DOWNLOAD,
          {0, 0, 1}, {1000, 0, 0}, {1100, 1, 0}, {1200, 1, 1}, {1201, 1, 1}, {1300, 0, 1}, {1400, 0, 0}, {1401, 0, 0});
    CHECK("Request-S2Download, open sent nothing", RESET_LINES_DOWNLOAD,
          {1100, 1, 0}, {1200, 1, 1}, {1300, 0, 1}, {1400, 0, 0});
    CHECK("esptool USBJTAGSerialReset", RESET_LINES_DOWNLOAD,
          {0, 0, 0}, {100, 1, 0}, {200, 1, 1}, {201, 0, 1}, {202, 0, 1}, {302, 0, 0});
    CHECK("esptool ClassicReset", RESET_LINES_DOWNLOAD, {0, 0, 0}, {10, 0, 1}, {110, 1, 0}, {160, 0, 0});

    // Window limits
    CHECK("49 ms", RESET_LINES_IGNORED, {0, 0, 0}, {10, 0, 1}, {59, 0, 0});
    CHECK("50 ms", RESET_LINES_RESTART, {0, 0, 0}, {10, 0, 1}, {60, 0, 0});
    CHECK("500 ms", RESET_LINES_RESTART, {0, 0, 0}, {10, 0, 1}, {510, 0, 0});
    CHECK("501 ms", RESET_LINES_IGNORED, {0, 0, 0}, {10, 0, 1}, {511, 0, 0});
    printf("%d failed\n", s_failed);
    return s_failed != 0;
}
