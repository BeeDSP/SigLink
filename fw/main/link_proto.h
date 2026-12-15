// L2 link protocol (docs/02-link-protocol.md): framing, CRC, parser.
// Pure C, no ESP-IDF dependency, so it can be unit-tested on a host.
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define LINK_SOF            0xA5
#define LINK_PROTO_VERSION  1
#define LINK_MAX_PAYLOAD    8192
#define LINK_OVERHEAD       7               // SOF + SEQ + CMD + LEN(2) + CRC(2)
#define LINK_MAX_FRAME      (LINK_MAX_PAYLOAD + LINK_OVERHEAD)
#define LINK_INTERBYTE_MS   50

enum {
    LINK_CMD_HELLO = 0x00,
    LINK_CMD_WRITE = 0x01,
    LINK_CMD_READ  = 0x02,
    LINK_CMD_DSP_RESET = 0x03,      // v1-compatible extension (docs/02 §9), HELLO caps bit0
    LINK_CMD_EEPROM_WP = 0x04,      // v1-compatible extension (docs/02 §9), HELLO caps bit1
};

enum {
    LINK_ST_OK            = 0x00,
    LINK_ST_UNKNOWN_CMD   = 0x01,
    LINK_ST_BAD_LEN       = 0x02,
    LINK_ST_I2C_NACK      = 0x10,
    LINK_ST_I2C_TIMEOUT   = 0x11,
    LINK_ST_I2C_BUS       = 0x12,
};

/** CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no reflection, xorout 0). */
uint16_t link_crc16(const uint8_t *data, size_t len);

/**
 * Build a frame into out (capacity >= LINK_OVERHEAD + payload_len).
 * payload may be NULL when the payload is already in place at out + 5.
 * Returns the frame length.
 */
size_t link_encode(uint8_t *out, uint8_t seq, uint8_t cmd, const uint8_t *payload, uint16_t payload_len);

typedef void (*link_frame_cb)(void *ctx, uint8_t seq, uint8_t cmd, const uint8_t *payload, uint16_t len);

/**
 * Parser (docs/02 §6, C3 side): HUNT_SOF -> HEADER -> PAYLOAD -> CRC.
 * Bad CRC or LEN > MAX_PAYLOAD: rescan from the byte right after that SOF.
 * Mid-frame with no byte for LINK_INTERBYTE_MS: drop everything buffered.
 */
typedef struct {
    uint8_t buf[LINK_MAX_FRAME];
    size_t len;
    uint32_t last_rx_ms;
    uint32_t dropped;            // frames dropped (bad CRC / LEN / timeout), for the UART log
} link_parser_t;

void link_parser_reset(link_parser_t *p);

/** Free space for the next link_parser_commit() (always > 0 after link_parser_process()). */
static inline uint8_t *link_parser_tail(link_parser_t *p, size_t *space)
{
    *space = sizeof(p->buf) - p->len;
    return p->buf + p->len;
}

/** Account n bytes written at link_parser_tail(), then deliver every complete frame to cb. */
void link_parser_commit(link_parser_t *p, size_t n, uint32_t now_ms, link_frame_cb cb, void *ctx);

/** Call when a read returned nothing: applies the inter-byte timeout. */
void link_parser_idle(link_parser_t *p, uint32_t now_ms);
