// L3 I2C side of the bridge (docs/03-adau1701-i2c.md §3, §6, §7).
// A pure bridge: 1 call = 1 I2C transaction, no knowledge of the ADAU memory map.
#pragma once

#include <stddef.h>
#include <stdint.h>

void bridge_i2c_init(void);

/**
 * One write transaction: S | dev W | buf[0] (addr_hi) | buf[1] (addr_lo) | data... | P.
 * buf = [addr_hi, addr_lo, data...], len >= 3. Returns an L2 status.
 */
uint8_t bridge_i2c_write(uint8_t dev, const uint8_t *buf, size_t len);

/** One repeated-start read: S | dev W | addr_hi | addr_lo | Sr | dev R | n bytes | P. Returns an L2 status. */
uint8_t bridge_i2c_read(uint8_t dev, uint16_t addr, uint8_t *out, size_t n);
