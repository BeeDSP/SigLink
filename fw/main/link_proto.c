#include "link_proto.h"

#include <string.h>

uint16_t link_crc16(const uint8_t *data, size_t len)
{
    uint16_t crc = 0xFFFF;
    for (size_t i = 0; i < len; i++) {
        crc ^= (uint16_t)data[i] << 8;
        for (int b = 0; b < 8; b++) {
            crc = (crc & 0x8000) ? (uint16_t)((crc << 1) ^ 0x1021) : (uint16_t)(crc << 1);
        }
    }
    return crc;
}

size_t link_encode(uint8_t *out, uint8_t seq, uint8_t cmd, const uint8_t *payload, uint16_t payload_len)
{
    out[0] = LINK_SOF;
    out[1] = seq;
    out[2] = cmd;
    out[3] = (uint8_t)(payload_len >> 8);
    out[4] = (uint8_t)payload_len;
    if (payload != NULL && payload_len > 0 && payload != out + 5) {
        memmove(out + 5, payload, payload_len);
    }
    uint16_t crc = link_crc16(out + 1, 4u + payload_len);
    out[5 + payload_len] = (uint8_t)(crc >> 8);
    out[6 + payload_len] = (uint8_t)crc;
    return LINK_OVERHEAD + payload_len;
}

void link_parser_reset(link_parser_t *p)
{
    p->len = 0;
}

static void drop_front(link_parser_t *p, size_t n)
{
    if (n >= p->len) {
        p->len = 0;
        return;
    }
    memmove(p->buf, p->buf + n, p->len - n);
    p->len -= n;
}

static void process(link_parser_t *p, link_frame_cb cb, void *ctx)
{
    for (;;) {
        // HUNT_SOF: drop junk before the first SOF.
        size_t i = 0;
        while (i < p->len && p->buf[i] != LINK_SOF) {
            i++;
        }
        drop_front(p, i);
        if (p->len < 5) {
            return;                                     // need the header
        }
        uint16_t plen = (uint16_t)((p->buf[3] << 8) | p->buf[4]);
        if (plen > LINK_MAX_PAYLOAD) {
            p->dropped++;
            drop_front(p, 1);                           // rescan after this SOF
            continue;
        }
        size_t flen = LINK_OVERHEAD + plen;
        if (p->len < flen) {
            return;                                     // need the rest
        }
        uint16_t crc = (uint16_t)((p->buf[5 + plen] << 8) | p->buf[6 + plen]);
        if (crc != link_crc16(p->buf + 1, 4u + plen)) {
            p->dropped++;
            drop_front(p, 1);                           // rescan after this SOF
            continue;
        }
        cb(ctx, p->buf[1], p->buf[2], p->buf + 5, plen);
        drop_front(p, flen);
    }
}

void link_parser_commit(link_parser_t *p, size_t n, uint32_t now_ms, link_frame_cb cb, void *ctx)
{
    if (n == 0) {
        link_parser_idle(p, now_ms);
        return;
    }
    if (p->len > 0 && (uint32_t)(now_ms - p->last_rx_ms) > LINK_INTERBYTE_MS) {
        // The bytes already buffered are a stale partial frame: drop them, keep the new ones.
        p->dropped++;
        memmove(p->buf, p->buf + p->len, n);
        p->len = 0;
    }
    p->len += n;
    p->last_rx_ms = now_ms;
    process(p, cb, ctx);
}

void link_parser_idle(link_parser_t *p, uint32_t now_ms)
{
    if (p->len > 0 && (uint32_t)(now_ms - p->last_rx_ms) > LINK_INTERBYTE_MS) {
        p->dropped++;
        p->len = 0;
    }
}
