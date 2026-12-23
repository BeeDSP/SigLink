// DTR/RTS reset requests on the ESP32-S2 (usb_link_tusb.c), kept free of ESP-IDF so that
// fw/test/test_reset_lines.c can run it on a PC.
//
// A deliberate reset (esptool, siglink-setup.ps1, the plugin's test reboot) holds RTS=1/DTR=0
// for about 100 ms, then releases it. A host that just opens the port goes through the same
// states: Windows leaves RTS=1/DTR=0 after enumeration, and .NET SerialPort.Open() then drops
// RTS (docs/05). So a release counts as a reset only if
//   - the hold lasted RESET_HOLD_MIN_MS..RESET_HOLD_MAX_MS, measured from the last time the
//     host sent RTS=1/DTR=0, and
//   - the host had set some other state since the board was attached ("armed"): the state
//     Windows leaves after enumeration is never a reset pulse, whenever the port is opened.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#define RESET_HOLD_MIN_MS 50
#define RESET_HOLD_MAX_MS 500

typedef struct {
    bool armed;         // a state other than RTS=1/DTR=0 was seen since attach
    bool in_reset;      // RTS=1, DTR=0 now
    bool io0_low;       // DTR=1, RTS=0 seen since the last idle state
    int64_t since_us;   // last RTS=1/DTR=0 request
} reset_lines_t;

typedef enum {
    RESET_LINES_NONE,       // nothing to do
    RESET_LINES_IGNORED,    // RTS released, but this was a port open, not a reset
    RESET_LINES_RESTART,
    RESET_LINES_DOWNLOAD,   // restart into the ROM download mode
} reset_lines_action_t;

/// Feed one SET_CONTROL_LINE_STATE. held_ms is set when RTS is released (any action but NONE).
static inline reset_lines_action_t reset_lines_update(reset_lines_t *s, bool dtr, bool rts,
                                                      int64_t now_us, int *held_ms)
{
    reset_lines_action_t action = RESET_LINES_NONE;
    if (dtr && !rts) {
        s->io0_low = true;
    }
    if (rts && !dtr) {
        s->in_reset = true;
        s->since_us = now_us;
        return RESET_LINES_NONE;
    }
    if (s->in_reset) {
        s->in_reset = false;
        int64_t held = (now_us - s->since_us) / 1000;
        *held_ms = held > INT32_MAX ? INT32_MAX : (int)held;
        if (s->armed && held >= RESET_HOLD_MIN_MS && held <= RESET_HOLD_MAX_MS) {
            return s->io0_low ? RESET_LINES_DOWNLOAD : RESET_LINES_RESTART;
        }
        action = RESET_LINES_IGNORED;
    }
    s->armed = true;
    if (!dtr && !rts) {
        s->io0_low = false;
    }
    return action;
}
