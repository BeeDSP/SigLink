if(IDF_TARGET STREQUAL "esp32s2")
    set(usb_src "usb_link_tusb.c")          # USB-OTG + TinyUSB CDC (espressif/esp_tinyusb, idf_component.yml)
    set(usb_req "")
else()
    set(usb_src "usb_link_usj.c")           # built-in USB-Serial-JTAG
    set(usb_req "esp_driver_usb_serial_jtag")
endif()

idf_component_register(
    SRCS "main.c" "link_proto.c" "bridge_i2c.c" "${usb_src}"
    INCLUDE_DIRS "."
    PRIV_REQUIRES ${usb_req} esp_driver_i2c esp_driver_gpio esp_timer
)
