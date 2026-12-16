// ESP32-C3: L2 over the built-in USB-Serial-JTAG CDC port (VID:PID 303A:1001).
// DTR/RTS resets (esptool, plugin test reboot) are handled by the USJ hardware itself.

#include "usb_link.h"

#include "driver/usb_serial_jtag.h"
#include "esp_log.h"
#include "esp_rom_sys.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"

static const char *TAG = "usb";

void usb_link_init(void)
{
    // ROM printf channel 2 = USB-Serial-JTAG. Detach it so nothing but L2 frames reach USB
    // (panic/early-log output then goes to UART0 only).
    esp_rom_install_channel_putc(2, NULL);

    usb_serial_jtag_driver_config_t ucfg = {
        .rx_buffer_size = 16 * 1024,                    // >= MAX_PAYLOAD + 7 + margin
        .tx_buffer_size = 16 * 1024,                    // largest response: READ 8191 B
    };
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&ucfg));
    ESP_LOGI(TAG, "USB-Serial-JTAG link up");
}

size_t usb_link_read(uint8_t *buf, size_t max, uint32_t timeout_ms)
{
    int r = usb_serial_jtag_read_bytes(buf, max, pdMS_TO_TICKS(timeout_ms));
    return r > 0 ? (size_t)r : 0;
}

void usb_link_write(const uint8_t *buf, size_t len)
{
    size_t off = 0;
    int64_t deadline = esp_timer_get_time() + USB_LINK_TX_TIMEOUT_MS * 1000;
    while (off < len) {
        int w = usb_serial_jtag_write_bytes(buf + off, len - off, pdMS_TO_TICKS(USB_LINK_TX_TIMEOUT_MS));
        if (w > 0) {
            off += (size_t)w;
        } else if (esp_timer_get_time() > deadline) {
            ESP_LOGW(TAG, "tx timeout, dropped %u/%u bytes", (unsigned)(len - off), (unsigned)len);
            return;
        }
    }
}
