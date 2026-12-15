// SigLink bridge: USB-Serial-JTAG (CDC) <-> I2C. docs/02-link-protocol.md, docs/03-adau1701-i2c.md.
// Logs go to UART0 only; USB carries nothing but L2 frames (docs/02 §8).

#include <string.h>

#include "bridge_i2c.h"
#include "driver/gpio.h"
#include "driver/usb_serial_jtag.h"
#include "esp_log.h"
#include "esp_rom_sys.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "link_proto.h"

static const char *TAG = "siglink";

#define FW_VER_MAJOR 1
#define FW_VER_MINOR 3
#define USB_TX_TIMEOUT_MS 10
#define RESET_GPIO CONFIG_SIGLINK_ADAU_RESET_GPIO
#define RESET_PULSE_MS 10

#define WP_GPIO CONFIG_SIGLINK_EEPROM_WP_GPIO

// HELLO caps (docs/02 §9): bit0 = CMD 0x03 DSP_RESET, bit1 = CMD 0x04 EEPROM_WP.
#define CAP_DSP_RESET 0x0001
#define CAP_EEPROM_WP 0x0002

static link_parser_t s_parser;
static uint8_t s_tx[LINK_MAX_FRAME];
static bool s_wp_released_low;          // true = EEPROM writable (WP pulled low)
static uint32_t s_last_req_ms;

static uint32_t now_ms(void);

// EEPROM WP on WP_GPIO, open-drain: released = board pull-up = protected; low = writable.
static void wp_init(void)
{
#if WP_GPIO >= 0
    gpio_set_level(WP_GPIO, 1);
    gpio_config_t io = {
        .pin_bit_mask = 1ULL << WP_GPIO,
        .mode = GPIO_MODE_INPUT_OUTPUT_OD,
        .pull_up_en = GPIO_PULLUP_ENABLE,
    };
    ESP_ERROR_CHECK(gpio_config(&io));
    gpio_set_level(WP_GPIO, 1);
    ESP_LOGI(TAG, "EEPROM WP on GPIO%d: protected", WP_GPIO);
#endif
}

static void wp_set(bool protect)
{
#if WP_GPIO >= 0
    gpio_set_level(WP_GPIO, protect ? 1 : 0);
    s_wp_released_low = !protect;
    ESP_LOGI(TAG, "EEPROM WP: %s", protect ? "protected" : "WRITABLE");
#endif
}

// Safety net: never leave the EEPROM writable when the host went quiet (crash, unplug).
static void wp_poll(uint32_t now)
{
    if (s_wp_released_low && (uint32_t)(now - s_last_req_ms) > CONFIG_SIGLINK_EEPROM_WP_AUTO_MS) {
        ESP_LOGW(TAG, "EEPROM WP: auto re-protect after %d ms idle", CONFIG_SIGLINK_EEPROM_WP_AUTO_MS);
        wp_set(true);
    }
}

// ADAU1701 /RESET on RESET_GPIO: high = running.
static void dsp_reset_init(void)
{
#if RESET_GPIO >= 0
    gpio_config_t io = {
        .pin_bit_mask = 1ULL << RESET_GPIO,
        .mode = GPIO_MODE_OUTPUT,
    };
    gpio_set_level(RESET_GPIO, 1);                  // preload high so enabling the output can't glitch low
    ESP_ERROR_CHECK(gpio_config(&io));
    gpio_set_level(RESET_GPIO, 1);
    ESP_LOGI(TAG, "ADAU /RESET on GPIO%d released", RESET_GPIO);
#endif
}

static void dsp_reset_pulse(void)
{
#if RESET_GPIO >= 0
    gpio_set_level(RESET_GPIO, 0);
    vTaskDelay(pdMS_TO_TICKS(RESET_PULSE_MS));
    gpio_set_level(RESET_GPIO, 1);
    ESP_LOGI(TAG, "ADAU /RESET pulsed");
#endif
}

static uint32_t now_ms(void)
{
    return (uint32_t)(esp_timer_get_time() / 1000);
}

// Write a whole frame; give up after USB_TX_TIMEOUT_MS when the host isn't reading (docs/02 §8).
static void usb_send(const uint8_t *buf, size_t len)
{
    size_t off = 0;
    int64_t deadline = esp_timer_get_time() + USB_TX_TIMEOUT_MS * 1000;
    while (off < len) {
        int w = usb_serial_jtag_write_bytes(buf + off, len - off, pdMS_TO_TICKS(USB_TX_TIMEOUT_MS));
        if (w > 0) {
            off += (size_t)w;
        } else if (esp_timer_get_time() > deadline) {
            ESP_LOGW(TAG, "tx timeout, dropped %u/%u bytes", (unsigned)(len - off), (unsigned)len);
            return;
        }
    }
}

// Response: s_tx[5] = STATUS, data (data_len bytes) already at s_tx + 6.
static void respond(uint8_t seq, uint8_t cmd, uint8_t status, uint16_t data_len)
{
    s_tx[5] = status;
    size_t n = link_encode(s_tx, seq, cmd, NULL, (uint16_t)(1 + data_len));
    usb_send(s_tx, n);
}

static void on_frame(void *ctx, uint8_t seq, uint8_t cmd, const uint8_t *p, uint16_t len)
{
    (void)ctx;
    s_last_req_ms = now_ms();
    switch (cmd) {
    case LINK_CMD_HELLO: {                              // any LEN, payload ignored; never touches I2C
        uint8_t *d = s_tx + 6;
        memcpy(d, "SGLK", 4);
        d[4] = LINK_PROTO_VERSION;
        d[5] = FW_VER_MAJOR;
        d[6] = FW_VER_MINOR;
        d[7] = (uint8_t)(LINK_MAX_PAYLOAD >> 8);
        d[8] = (uint8_t)LINK_MAX_PAYLOAD;
        uint16_t caps = ((RESET_GPIO >= 0) ? CAP_DSP_RESET : 0) | ((WP_GPIO >= 0) ? CAP_EEPROM_WP : 0);
        d[9] = (uint8_t)(caps >> 8);
        d[10] = (uint8_t)caps;
        respond(seq, cmd, LINK_ST_OK, 11);
        break;
    }
    case LINK_CMD_WRITE:                                // dev, addr(2), data[N>=1]
        if (len < 4) {
            respond(seq, cmd, LINK_ST_BAD_LEN, 0);
            break;
        }
        respond(seq, cmd, bridge_i2c_write(p[0], p + 1, len - 1u), 0);
        break;
    case LINK_CMD_READ: {                               // dev, addr(2), n(2); 1 <= n <= MAX-1
        if (len != 5) {
            respond(seq, cmd, LINK_ST_BAD_LEN, 0);
            break;
        }
        uint16_t addr = (uint16_t)((p[1] << 8) | p[2]);
        uint16_t n = (uint16_t)((p[3] << 8) | p[4]);
        if (n < 1 || n > LINK_MAX_PAYLOAD - 1) {
            respond(seq, cmd, LINK_ST_BAD_LEN, 0);
            break;
        }
        uint8_t st = bridge_i2c_read(p[0], addr, s_tx + 6, n);
        respond(seq, cmd, st, st == LINK_ST_OK ? n : 0);
        break;
    }
    case LINK_CMD_DSP_RESET:                            // payload ignored
        if (RESET_GPIO < 0) {
            respond(seq, cmd, LINK_ST_UNKNOWN_CMD, 0);
            break;
        }
        dsp_reset_pulse();
        respond(seq, cmd, LINK_ST_OK, 0);
        break;
    case LINK_CMD_EEPROM_WP:                            // wp u8: 1 = protect, 0 = writable
        if (WP_GPIO < 0) {
            respond(seq, cmd, LINK_ST_UNKNOWN_CMD, 0);
            break;
        }
        if (len != 1 || p[0] > 1) {
            respond(seq, cmd, LINK_ST_BAD_LEN, 0);
            break;
        }
        wp_set(p[0] == 1);
#if WP_GPIO >= 0
        s_tx[6] = (uint8_t)gpio_get_level(WP_GPIO);     // actual pin level, for diagnosis
#endif
        respond(seq, cmd, LINK_ST_OK, 1);
        break;
    default:
        respond(seq, cmd, LINK_ST_UNKNOWN_CMD, 0);
        break;
    }
}

void app_main(void)
{
    // ROM printf channel 2 = USB-Serial-JTAG. Detach it so nothing but L2 frames reach USB
    // (panic/early-log output then goes to UART0 only), then restore normal logging.
    esp_rom_install_channel_putc(2, NULL);
    esp_log_level_set("*", ESP_LOG_INFO);

    ESP_LOGI(TAG, "SigLink bridge fw %d.%d, proto %d", FW_VER_MAJOR, FW_VER_MINOR, LINK_PROTO_VERSION);

    usb_serial_jtag_driver_config_t ucfg = {
        .rx_buffer_size = 16 * 1024,                    // >= MAX_PAYLOAD + 7 + margin
        .tx_buffer_size = 16 * 1024,                    // largest response: READ 8191 B
    };
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&ucfg));
    wp_init();
    dsp_reset_init();
#if CONFIG_SIGLINK_ADAU_RESET_ON_BOOT
    dsp_reset_pulse();
#endif
    bridge_i2c_init();
    link_parser_reset(&s_parser);

    uint32_t last_dropped = 0;
    for (;;) {
        size_t space;
        uint8_t *tail = link_parser_tail(&s_parser, &space);
        int r = usb_serial_jtag_read_bytes(tail, space, pdMS_TO_TICKS(10));
        link_parser_commit(&s_parser, r > 0 ? (size_t)r : 0, now_ms(), on_frame, NULL);
        wp_poll(now_ms());
        if (s_parser.dropped != last_dropped) {
            ESP_LOGW(TAG, "parser dropped %u frame(s) so far", (unsigned)s_parser.dropped);
            last_dropped = s_parser.dropped;
        }
    }
}
