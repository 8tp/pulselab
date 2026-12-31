# Mouse details and OpenMouse

Press the name of the mouse in the toolbar, then **Details**, to see what the mouse and Windows say about the hardware. PulseLab
only reads. It never changes a setting of a mouse.

## What PulseLab reads

| | Where it comes from |
|---|---|
| Product, HID version, usage | The HID interface of the mouse |
| USB revision (`bcdDevice`), speed | The USB device. With a wireless mouse this is the receiver |
| Fastest endpoint | The most often the PC asks one of the USB endpoints. It says nothing about what arrives |
| Battery | A standard HID battery value or the Bluetooth battery service. Read once, when you open this window |
| Path, serial number, container | Under **Private identifiers**, because they can identify your mouse |

Many mice report their battery only to the maker's own software. Then PulseLab says that it is not available. The firmware version is
also something that only the maker's tool knows for certain.

`pulselab devices --details` prints the same. Do not post that output, it can contain serial numbers.

## OpenMouse

[OpenMouse](https://openmouse.app/) is a separate open source project that changes settings of many mice, such as DPI and rate. PulseLab contains
none of its code and works without it. There are two small links between them:

- **Open OpenMouse** opens [OpenMouse Control](https://control.openmouse.app/) in your browser. Nothing about you, your mouse or your runs is in
  the address.
- **Read Bridge status** asks OpenMouse Bridge, if it runs on your PC, for battery, DPI and rate. It is one request to
  `http://127.0.0.1:17846/v1/status`, sent when you press the button. The answer is shown and not stored. PulseLab ignores
  everything else in it, limits its size and waits two seconds at most.

Bridge lists all its mice, so a value need not belong to the one you chose in PulseLab. A value marked *cached* is what Bridge saw last.

The rate that is set in a tool, the rate a USB endpoint allows and the rate that arrives are three different things. Only the
Timing page measures the last one. Close other mouse tools while you record, because they can talk to the mouse at the same time.
