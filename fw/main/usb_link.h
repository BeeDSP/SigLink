// Host link transport: the byte pipe that carries L2 frames (docs/02 §1, §8).
//   ESP32-C3: USB-Serial-JTAG (usb_link_usj.c), the chip's own CDC port.
//   ESP32-S2: TinyUSB CDC-ACM on USB-OTG (usb_link_tusb.c), enumerated with the same
//             VID:PID 303A:1001 so the plugin finds both boards the same way.
// Nothing but L2 frames may ever be written here (no console, no logs).
#pragma once

#include <stddef.h>
#include <stdint.h>

void usb_link_init(void);

/** Read up to max bytes; waits at most timeout_ms for the first one. Returns the count (0 = none). */
size_t usb_link_read(uint8_t *buf, size_t max, uint32_t timeout_ms);

/**
 * Write a whole frame. Gives up (dropping the rest) when the host takes nothing for
 * USB_LINK_TX_TIMEOUT_MS, i.e. it is not reading (docs/02 §8).
 */
void usb_link_write(const uint8_t *buf, size_t len);

#define USB_LINK_TX_TIMEOUT_MS 10
