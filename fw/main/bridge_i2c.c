#include "bridge_i2c.h"

#include "driver/gpio.h"
#include "driver/i2c_master.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "link_proto.h"
#include "sdkconfig.h"

static const char *TAG = "i2c";

#define SDA_GPIO CONFIG_SIGLINK_I2C_SDA_GPIO
#define SCL_GPIO CONFIG_SIGLINK_I2C_SCL_GPIO
#define DEV_CACHE_SIZE 4

static i2c_master_bus_handle_t s_bus;

// docs/03 §6.2: accept any 7-bit dev; cache handles by address, evict the oldest when full.
static struct {
    i2c_master_dev_handle_t handle;
    uint8_t addr;
    uint32_t last_use;
} s_devs[DEV_CACHE_SIZE];
static uint32_t s_use_counter;

void bridge_i2c_init(void)
{
    i2c_master_bus_config_t cfg = {
        .i2c_port = -1,
        .sda_io_num = SDA_GPIO,
        .scl_io_num = SCL_GPIO,
        .clk_source = I2C_CLK_SRC_DEFAULT,
        .glitch_ignore_cnt = 7,
        .trans_queue_depth = 0,                 // synchronous transactions only
        .flags.enable_internal_pullup = CONFIG_SIGLINK_I2C_INTERNAL_PULLUP,
    };
    ESP_ERROR_CHECK(i2c_new_master_bus(&cfg, &s_bus));
    // The IDF driver logs every NACK at ERROR level (~7 ms on the 115200 UART console each),
    // which slows EEPROM ACK polling. Errors that matter are logged by finish() below.
    esp_log_level_set("i2c.master", ESP_LOG_NONE);
    ESP_LOGI(TAG, "bus up: SDA=GPIO%d SCL=GPIO%d %d Hz", SDA_GPIO, SCL_GPIO, CONFIG_SIGLINK_I2C_FREQ_HZ);
}

static i2c_master_dev_handle_t get_dev(uint8_t addr)
{
    int victim = 0;
    for (int i = 0; i < DEV_CACHE_SIZE; i++) {
        if (s_devs[i].handle != NULL && s_devs[i].addr == addr) {
            s_devs[i].last_use = ++s_use_counter;
            return s_devs[i].handle;
        }
        if (s_devs[i].handle == NULL) {
            victim = i;                                     // a free slot wins
            s_devs[victim].last_use = 0;
        } else if (s_devs[victim].handle != NULL && s_devs[i].last_use < s_devs[victim].last_use) {
            victim = i;
        }
    }
    if (s_devs[victim].handle != NULL) {
        i2c_master_bus_rm_device(s_devs[victim].handle);
        s_devs[victim].handle = NULL;
    }
    i2c_device_config_t dcfg = {
        .dev_addr_length = I2C_ADDR_BIT_LEN_7,
        .device_address = addr,
        .scl_speed_hz = CONFIG_SIGLINK_I2C_FREQ_HZ,
    };
    if (i2c_master_bus_add_device(s_bus, &dcfg, &s_devs[victim].handle) != ESP_OK) {
        s_devs[victim].handle = NULL;
        return NULL;
    }
    s_devs[victim].addr = addr;
    s_devs[victim].last_use = ++s_use_counter;
    return s_devs[victim].handle;
}

// docs/03 §6.3: 50 ms + 0.025 ms per byte on the bus.
static int xfer_timeout_ms(size_t bytes_on_bus)
{
    return 50 + (int)((bytes_on_bus * 25 + 999) / 1000);
}

// IDF 5.5 returns ESP_ERR_INVALID_STATE for both NACK and HW timeout, so classify here (docs/03 §6.4).
static uint8_t classify(esp_err_t err, uint8_t dev, int64_t elapsed_us, int timeout_ms)
{
    if (err == ESP_ERR_TIMEOUT || elapsed_us >= (int64_t)timeout_ms * 1000) {
        return LINK_ST_I2C_TIMEOUT;
    }
    if (err != ESP_ERR_INVALID_STATE) {
        return LINK_ST_I2C_BUS;
    }
    if (gpio_get_level(SDA_GPIO) == 0 || gpio_get_level(SCL_GPIO) == 0) {
        return LINK_ST_I2C_BUS;                             // a line is stuck low (e.g. unpowered ADAU)
    }
    switch (i2c_master_probe(s_bus, dev, 20)) {
    case ESP_ERR_NOT_FOUND: return LINK_ST_I2C_NACK;      // address NACK
    case ESP_OK:            return LINK_ST_I2C_NACK;      // address ACKed now: it was a data NACK
    case ESP_ERR_TIMEOUT:   return LINK_ST_I2C_TIMEOUT;
    default:                return LINK_ST_I2C_BUS;
    }
}

static uint8_t finish(const char *op, esp_err_t err, uint8_t dev, uint16_t addr, size_t n,
                      int64_t t0, int timeout_ms)
{
    if (err == ESP_OK) {
        return LINK_ST_OK;
    }
    uint8_t st = classify(err, dev, esp_timer_get_time() - t0, timeout_ms);
    // NACK is routine (EEPROM ACK polling, absent device): don't spend ~7 ms on a UART log line.
    if (st == LINK_ST_I2C_NACK) {
        ESP_LOGD(TAG, "%s dev=0x%02X addr=0x%04X n=%u: NACK", op, dev, addr, (unsigned)n);
    } else {
        ESP_LOGW(TAG, "%s dev=0x%02X addr=0x%04X n=%u: %s -> status 0x%02X",
                 op, dev, addr, (unsigned)n, esp_err_to_name(err), st);
    }
    if (st == LINK_ST_I2C_TIMEOUT || st == LINK_ST_I2C_BUS) {
        // docs/03 §7: 9 clocks + STOP + re-init, then report the error.
        esp_err_t r = i2c_master_bus_reset(s_bus);
        ESP_LOGW(TAG, "bus reset: %s", esp_err_to_name(r));
    }
    return st;
}

uint8_t bridge_i2c_write(uint8_t dev, const uint8_t *buf, size_t len)
{
    uint16_t addr = (uint16_t)((buf[0] << 8) | buf[1]);
    i2c_master_dev_handle_t h = get_dev(dev);
    if (h == NULL) {
        return LINK_ST_I2C_BUS;
    }
    int tmo = xfer_timeout_ms(len + 1);
    int64_t t0 = esp_timer_get_time();
    esp_err_t err = i2c_master_transmit(h, buf, len, tmo);
    return finish("write", err, dev, addr, len - 2, t0, tmo);
}

uint8_t bridge_i2c_read(uint8_t dev, uint16_t addr, uint8_t *out, size_t n)
{
    i2c_master_dev_handle_t h = get_dev(dev);
    if (h == NULL) {
        return LINK_ST_I2C_BUS;
    }
    const uint8_t a[2] = { (uint8_t)(addr >> 8), (uint8_t)addr };
    int tmo = xfer_timeout_ms(n + 4);
    int64_t t0 = esp_timer_get_time();
    // transmit_receive = repeated start, no STOP between the phases (docs/03 §3.2).
    esp_err_t err = i2c_master_transmit_receive(h, a, sizeof(a), out, n, tmo);
    return finish("read", err, dev, addr, n, t0, tmo);
}
