// ESP32-S2: L2 over TinyUSB CDC-ACM on the USB-OTG port (the S2 has no USB-Serial-JTAG).
//
// The device enumerates as VID:PID 303A:1001, like the C3's USB-Serial-JTAG CDC port, so the
// plugin and the setup script find either board the same way (plugin unchanged). Product
// string "SigLink ESP32-S2", serial = chip MAC, bcdDevice differs from the C3's.
//
// What the USJ hardware does on the C3 is emulated here in firmware (line_state_cb):
//   - RTS=1 with DTR=0 for about 100 ms, then released, restarts the chip (reset_lines.h: a
//     host that only opens the port passes through the same states and must not restart it),
//   - into the ROM download mode if DTR was set (IO0 low) before the reset, as in
//     esptool's reset sequences; a plain RTS pulse (plugin test reboot) just restarts.
// The ROM download mode then enumerates as a different device (303A:0002), i.e. a new COM
// port: the setup script waits for it (tools/siglink-setup.ps1).
//
// TinyUSB's TX FIFO is overwritable while DTR=0 by default, and the plugin keeps DTR=0:
// the project CMakeLists builds TinyUSB with CFG_TUD_CDC_TX_OVERWRITABLE_IF_NOT_CONNECTED=0,
// otherwise a long READ response would overwrite itself in the FIFO.

#include "usb_link.h"

#include <stdbool.h>

#include "device/dcd.h"
#include "esp_log.h"
#include "esp_private/periph_ctrl.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "hal/usb_wrap_ll.h"
#include "reset_lines.h"
#include "soc/rtc_cntl_reg.h"
#include "tinyusb.h"
#include "tinyusb_cdc_acm.h"
#include "tinyusb_default_config.h"

#if CFG_TUD_CDC_TX_OVERWRITABLE_IF_NOT_CONNECTED
#error "TinyUSB must be built with CFG_TUD_CDC_TX_OVERWRITABLE_IF_NOT_CONNECTED=0 (see fw/CMakeLists.txt)"
#endif

static const char *TAG = "usb";

#define ITF TINYUSB_CDC_ACM_0
#define REBOOT_DETACH_MS 100        // let the host see the disconnect before the ROM re-enumerates

static TaskHandle_t s_reader;       // the task blocked in usb_link_read()
static reset_lines_t s_lines;       // DTR/RTS state; TinyUSB task only

static void reboot_task(void *arg)
{
    bool download = (bool)(uintptr_t)arg;
    ESP_LOGW(TAG, "host reset over DTR/RTS: restarting%s", download ? " into ROM download mode" : "");
    tud_disconnect();
    vTaskDelay(pdMS_TO_TICKS(REBOOT_DETACH_MS));
    if (download) {
        // esp_restart() resets the CPU but not the USB peripheral, and the ROM then does not show
        // up on USB. Reset it here, as arduino-esp32 does (usb_persist_shutdown_handler).
        dcd_int_disable(0);
        PERIPH_RCC_ATOMIC() {
            usb_wrap_ll_reset_register();
        }
        REG_WRITE(RTC_CNTL_OPTION1_REG, RTC_CNTL_FORCE_DOWNLOAD_BOOT);   // esptool clears it after flashing
    }
    esp_restart();
}

static void line_state_cb(int itf, cdcacm_event_t *event)
{
    (void)itf;
    int held_ms = 0;
    reset_lines_action_t a = reset_lines_update(&s_lines, event->line_state_changed_data.dtr,
                                                event->line_state_changed_data.rts,
                                                esp_timer_get_time(), &held_ms);
    if (a == RESET_LINES_RESTART || a == RESET_LINES_DOWNLOAD) {
        xTaskCreate(reboot_task, "reboot", 3072, (void *)(uintptr_t)(a == RESET_LINES_DOWNLOAD), 20, NULL);
    } else if (a == RESET_LINES_IGNORED) {
        ESP_LOGI(TAG, "RTS released after %d ms: port open, not a reset", held_ms);
    }
}

static void usb_event_cb(tinyusb_event_t *event, void *arg)
{
    (void)arg;
    if (event->id == TINYUSB_EVENT_ATTACHED) {
        s_lines = (reset_lines_t){0};                   // the host sets the lines anew
    }
}

static void rx_cb(int itf, cdcacm_event_t *event)
{
    (void)itf;
    (void)event;
    if (s_reader != NULL) {
        xTaskNotifyGive(s_reader);
    }
}

void usb_link_init(void)
{
    s_reader = xTaskGetCurrentTaskHandle();
    const tinyusb_config_t tcfg = TINYUSB_DEFAULT_CONFIG(usb_event_cb);   // descriptors from sdkconfig (VID/PID/strings)
    ESP_ERROR_CHECK(tinyusb_driver_install(&tcfg));
    const tinyusb_config_cdcacm_t acm = {
        .cdc_port = ITF,
        .callback_rx = rx_cb,
        .callback_line_state_changed = line_state_cb,
    };
    ESP_ERROR_CHECK(tinyusb_cdcacm_init(&acm));
    ESP_LOGI(TAG, "TinyUSB CDC link up (VID:PID %04X:%04X)", TINYUSB_ESPRESSIF_VID,
             CONFIG_TINYUSB_DESC_CUSTOM_PID);
}

size_t usb_link_read(uint8_t *buf, size_t max, uint32_t timeout_ms)
{
    size_t n = 0;
    if (tinyusb_cdcacm_read(ITF, buf, max, &n) == ESP_OK && n > 0) {
        return n;
    }
    // rx_cb notifies on new data; a notification that raced with the read above is kept pending.
    ulTaskNotifyTake(pdTRUE, pdMS_TO_TICKS(timeout_ms));
    if (tinyusb_cdcacm_read(ITF, buf, max, &n) != ESP_OK) {
        return 0;
    }
    return n;
}

void usb_link_write(const uint8_t *buf, size_t len)
{
    size_t off = 0;
    int64_t last_progress = esp_timer_get_time();
    while (off < len) {
        size_t w = tinyusb_cdcacm_write_queue(ITF, buf + off, len - off);
        if (w > 0) {
            off += w;
            last_progress = esp_timer_get_time();
            tinyusb_cdcacm_write_flush(ITF, 0);         // non-blocking kick
        } else if (esp_timer_get_time() - last_progress > USB_LINK_TX_TIMEOUT_MS * 1000) {
            ESP_LOGW(TAG, "tx timeout, dropped %u/%u bytes", (unsigned)(len - off), (unsigned)len);
            return;
        } else {
            vTaskDelay(1);                              // FIFO full: wait for the host to take some
        }
    }
    tinyusb_cdcacm_write_flush(ITF, 0);
}
