# L1: The SigmaStudio plugin (SigmaStudio ↔ SigLink plugin)

> Part of the SigLink doc set (see [README](README.md)). Draft v0.1.
> Source: an earlier channel plugin of the same author (talked BLE to a device carrying an ADAU1701) that ran in SigmaStudio. The **plugin-side** behaviour described here was proven there. Points that are not certain are marked **(Q#)**, matching the open questions in the README.

## 1. How SigmaStudio loads the plugin

- SigmaStudio is a **.NET Framework, x86** application. A plugin is a class library (DLL) whose classes inherit from SigmaStudio's base classes and carry attributes for discovery:
  - Classes inheriting `BaseChannel` with `[PCprotocol("<name>")]` + `[Category("Channel")]` → appear in the Toolbox under **Channel**.
  - Classes inheriting `BaseHWdriver` with `[PCprotocol]` + `[PartProtocol]` + `[PartNumber]` → the driver that SigmaStudio **instantiates itself** when the channel is wired to an IC.
- The user drags the channel block onto the schematic and wires it to the IC block (ADAU1701 = family **"Sigma100"**). SigmaStudio asks the channel which driver to use (`ForceHWdriver`), creates the driver, then hands it back to the channel (`SetHWDriverAndIC`). From then on, every operation (Link-Compile-Download, slider, readback) is a call to the driver's `Read`/`Write`/`ReadWrite`.

## 2. Build and deploy

| Item | Value |
|---|---|
| Project type | Class library, **.NET Framework 4.7.2**, SDK-style csproj (`plugin/SigLink/SigLink.csproj`), with `Microsoft.NETFramework.ReferenceAssemblies` so it builds without the targeting pack |
| SigmaStudio path | MSBuild property `SigmaStudioDir`, set in `plugin/Directory.Build.local.props` (git-ignored; see the `.example`). The build fails with a clear message if `BaseLib.dll` is not found there. |
| OS | **No Windows version check.** Serial I/O works on any Windows that runs .NET 4.7.2. (The earlier plugin required Win10 only because of BLE/WebView2.) |
| Platform | **x86** (build x86 only; AnyCPU/x64 are not used) |
| References from the **SigmaStudio installation folder** (set `Private=False` / Copy Local = false so they are not copied out) | `BaseLib.dll` (namespaces `Analog.BaseLib.Channel`, `Analog.BaseLib.IC`, …), `FixIntLib.dll` (type `FixInt32Package`), `Northwoods.Go.dll` (types appearing in BaseChannel signatures, e.g. `OnContextClick(GoInputEventArgs, GoView)`), `DataLib.dll` (the earlier plugin referenced it; may not be needed) |
| Framework references | `System`, `System.Windows.Forms`, `System.Drawing`, `System.IO.Ports` (COM), `System.Management` (WMI, find COM ports by VID/PID) |
| Embedded resources | Toolbox icon 16×16 `.ico` (named in `[ToolboxBitmap]`), logo `.png` for the block. Resource name = `<RootNamespace>.<file name>` |
| **Do not** reference | `SStudio.exe` or SigmaStudio internals other than the classes above |
| Deploy | **Either** register it in `%APPDATA%\Analog Devices\SigmaStudio 4.7\addins.xml` with an absolute folder: `<addin name="SigLink.dll" path="D:\...\bin\x86\Debug" Enabled="True" />` (`plugin/install.ps1` does this; close SigmaStudio first), **or** copy `SigLink.dll` into the SigmaStudio install folder and add the entry with `path="."`. The add-in list is read at start-up. |

Namespaces/assemblies (verified against SigmaStudio 4.7 metadata, Q9): `Analog.BaseLib.Channel` in **BaseLib.dll** (BaseChannel, BaseHWdriver, IAsyncRead, AsyncReadHandler, AsyncReadArgs, HWdriverKey, the attributes); `Analog.BaseLib.IC` in **DataLib.dll** (`Package`, `PackageReturn`, `ComStatus`) and in BaseLib.dll (`BaseIC`, `FixInt32Package`). So `DataLib.dll` **is** required.

**Recommend one DLL.** The earlier plugin split into 2 DLLs (the second loaded by reflection) only because of heavy BLE/WebView2 dependencies. SigLink only needs `System.IO.Ports` + `System.Management`.

### 2.1 SigmaStudio API as used (compiled and run in the earlier plugin)

This doc does not have the full signatures of the SigmaStudio API (**Q9**: confirm with VS Object Browser on the DLL). Below is **exactly how** the earlier plugin used it, compiled and run:

| API | How it was used |
|---|---|
| `BaseChannel` | ctor `()`; deserialize ctor `(SerializationInfo info, StreamingContext context) : base(info, context)`; **no** `GetObjectData` override needed; overrides: `int AllowedIC { get; }`, `void FinishDeserialization()`, `BaseHWdriver CleanHWDriver(BaseIC)`, `void Dispose()`, `string ForceHWdriver(int cs, string pcProtocol, string partNum)` (protected), `Control CreateCtrl(int i)`, `bool OnContextClick(GoInputEventArgs, GoView)`, `bool UpdateComs(int cs)`, `int PCdevicesCount(string pcProtocol)` (protected), `void SetHWDriverAndIC(HWdriverKey key, BaseHWdriver driver, BaseIC ic)` (protected); protected field `int _bShowCommsError` |
| `cs` (in `ForceHWdriver`, `UpdateComs`) | Chip-select / index of the IC on the channel. Not used, just passed back to `base`. |
| `HWdriverKey` | Only passed through to `base.SetHWDriverAndIC`. No need to create one. |
| `BaseHWdriver` | ctor `()`; overrides: `bool DoCommunicationInit()`, `PackageReturn Read(Package)`, `PackageReturn Read(Package[])`, `bool Write(Package)`, `bool Write(Package[])`, `PackageReturn ReadWrite(Package[])` |
| `IAsyncRead` | 1 method: `void RegisterAsyncReadCallback(AsyncReadHandler handler)` |
| `AsyncReadHandler` | Delegate invoked as `handler(null, new AsyncReadArgs(pack, packReturn))`; i.e. (sender object, AsyncReadArgs). Failure: `handler(null, new AsyncReadArgs(null, null))`. |
| `PackageReturn` | ctor `()` or `(string name, Array data)`; properties `Name` (string), `ReturnData` (**Array**), `ReturnBytes` (**Array**); field `ReadAddress` (**uint**) |
| `Package` | Fields `parameterName` (string), `address` (**uint**), `values` (byte[]), `mode` (int), `read` (bool), `readwrite` (bool), `status` (ComStatus), `sender`, `chip`, `deviceAddress` (int), `capture` (bool), `ReadBackAddress` (int), and others not used by SigLink |
| `ComStatus` | Uses the member `ComStatus.Sent` |
| `FixInt32Package : Package` | Namespace `Analog.BaseLib.IC`. Property `Values` (byte[], settable), `TruncatedValue` (double, get) |
| `BaseHWdriver.ChipAddress` | int property. SigLink derives the 7-bit I2C address from it: `0x68–0x6F` → `>> 1`, `0x34–0x37` as is, anything else → `0x34` (logged once). |
| Attributes | `PCprotocol(string)`, `PartProtocol(string)`, `PartNumber(string)` (namespace `Analog.BaseLib.Channel`); `Category`, `Description` (System.ComponentModel); `ToolboxBitmap` (System.Drawing) |

## 3. Class structure

```
SigLinkChannel : BaseChannel                [PCprotocol("SigLink")] [Category("Channel")] [Serializable] …
  ├─ owns ILinkTransport  (one instance per channel)
  └─ SetHWDriverAndIC → driver.Attach(transport)

SigLinkDriver : BaseHWdriver, IAsyncRead    [PCprotocol("SigLink")] [PartProtocol("I2C")] [PartNumber("SigLinkDriver")]
  └─ Read/Write/ReadWrite → Adau1701Mapper → ILinkTransport

Adau1701              Package → sequence of L2 ops (safeload, readback, masking, splitting)  (§6)
ILinkTransport        Run(job) on one worker thread; ILinkOps = WRITE/READ/DSP_RESET  (§7, L2)
SerialLinkTransport   COM port, framing/CRC, retry, detection                     (L2)
TransportHub          one shared, ref-counted transport per process               (README D11)
```

The names `SigLink`, `SigLinkChannel`, `SigLinkDriver` are **placeholders**. The rule that matters:

- The **protocol** string (`"SigLink"`) must be identical in 4 places:
  - `[PCprotocol]` on the channel
  - `[PCprotocol]` on the driver
  - the comparison in `ForceHWdriver`
  - the comparison in `PCdevicesCount`
- The **part number** string (`"SigLinkDriver"`) must be identical in 2 places: `[PartNumber]` on the driver and the value returned by `ForceHWdriver`.

## 4. The channel: `BaseChannel`

### 4.1 Attributes

```csharp
[PCprotocol("SigLink")]
[Category("Channel")]
[ToolboxBitmap(typeof(SigLinkChannel), "SigLink_16.ico")]
[Description("SigLink")]                       // toolbox name, display only
[Serializable]                                  // the channel is saved in the project file
public class SigLinkChannel : BaseChannel { … }
```

### 4.2 Lifecycle

| Member | Called when | Must do |
|---|---|---|
| `SigLinkChannel()` | User drags in a new block | `Init()`: create the transport, subscribe to `ConnectionChanged`, start detection |
| `SigLinkChannel(SerializationInfo, StreamingContext) : base(info, context)` | **Opening a project** that already has the block | Also `Init()`. **Missing this means opening an old project has no transport.** |
| `FinishDeserialization()` | After deserialization | Empty |
| `CleanHWDriver(BaseIC ic)` | SigmaStudio detaches the driver from the IC | Only `return base.CleanHWDriver(ic)`. **Keep the transport alive**, since SigmaStudio may attach a driver again (`SetHWDriverAndIC`). The earlier plugin stopped the transport here and never restarted it. Close it only in `Dispose`. |
| `Dispose()` | Block deleted / project closed | Guard against repeated calls (`_disposed`), dispose the transport (close the COM port, stop the thread), `Cleanup()`, `base.Dispose()` |

### 4.3 Required overrides

```csharp
public override int AllowedIC => 1;                       // one IC per channel

protected override string ForceHWdriver(int cs, string pcProtocol, string partNum)
    => (pcProtocol == "SigLink" && partNum == "Sigma100") ? "SigLinkDriver"
                                                          : base.ForceHWdriver(cs, pcProtocol, partNum);

protected override int PCdevicesCount(string pcProtocol)
    => pcProtocol == "SigLink" ? 1 : 0;                   // v1: always 1 (Q4)

protected override void SetHWDriverAndIC(HWdriverKey key, BaseHWdriver driver, BaseIC ic)
{
    base.SetHWDriverAndIC(key, driver, ic);
    if (driver is SigLinkDriver d) d.Attach(_transport);  // the only place to inject the transport into the driver
}

public override bool UpdateComs(int cs) => true;
```

- `"Sigma100"` is the part-family name of the ADAU1701 in SigmaStudio.
- `PCdevicesCount` = 1 even when nothing is plugged in. This is the behaviour proven in the earlier plugin. When there is no device, `Write` returns `false` and SigmaStudio reports a communication error. Returning 0/1 by connection state is an option to test later **(Q4)**.
- BaseChannel has a protected `int _bShowCommsError` field. Setting it back to 1 (`Interlocked.Exchange`) appears to re-enable SigmaStudio's "communication error" dialog. It can be called on reconnect. Optional.

### 4.4 UI on the block

`public override Control CreateCtrl(int i)`:
- `i == -1`: return a `PictureBox` with the logo (from the embedded resource).
- Otherwise: return a small `Panel` (~140×80) containing one **status label**:
  - grey `"Not connected"`
  - green `"<device name> (COMx)"` when connected

Updates come from the transport's `ConnectionChanged(bool connected, string name)` event, which fires on a background thread. **You must** check `label.IsHandleCreated`, then use `label.BeginInvoke(...)` to change it.

- Below the label: a **Reset DSP** button (enabled while connected) → L2 `DSP_RESET` (fw ≥ 1.1 with a reset GPIO).

`public override bool OnContextClick(GoInputEventArgs evt, GoView view) => true;` (no right-click menu in v1).

## 5. The driver: `BaseHWdriver, IAsyncRead`

```csharp
[PCprotocol("SigLink")]
[PartProtocol("I2C")]
[PartNumber("SigLinkDriver")]
public class SigLinkDriver : BaseHWdriver, IAsyncRead
{
    public SigLinkDriver() { }                                    // SigmaStudio calls the parameterless ctor
    public void Attach(ILinkTransport t) { _t = t; }
    public override bool DoCommunicationInit() => true;
    public override bool          Write(Package pack);            // §6.1
    public override bool          Write(Package[] packs);         // §6.2
    public override PackageReturn Read(Package pack);             // §6.3
    public override PackageReturn ReadWrite(Package[] packs);     // §6.4
    public override PackageReturn Read(Package[] packs);          // not supported: log + return null
    public void RegisterAsyncReadCallback(AsyncReadHandler h);    // IAsyncRead: store the handler (+= multicast)
}
```

- Every method copies `_t` into a local variable before use (`var t = _t; if (t == null) …`), to avoid racing with `Cleanup`.
- When `_t == null` or not connected: `Write` → `false`, `Read` → fire the failure callback, `ReadWrite` → `null`.
- BaseHWdriver has other Read/Write overloads. The earlier plugin did not override them and SigmaStudio never called them. v1 does not override them either.

## 6. What SigmaStudio sends down, and the mapping to L2

### 6.0 `Package`

| Field | Type / meaning |
|---|---|
| `parameterName` (string) | Kind of data. Known values: `"Program Data"` (Program RAM), `"Param"` (all of Param RAM), `"IC 1.HWConFiguration"` (config register block), `"IC 1.CoreRegister"` (core control register). Anything else is a parameter of a specific cell (live tuning). The `"IC 1."` prefix is the IC name in the project, so compare with `EndsWith("HWConFiguration")` / `EndsWith("CoreRegister")`. |
| `address` (int) | 16-bit **subaddress** on the ADAU1701, i.e. a **word/register address**, not a byte address. Param RAM `0x0000–0x03FF`, Program RAM `0x0400–0x07FF`, registers `0x0800–0x0827`. |
| `values` (byte[]) | Data in **big-endian**, exactly as the bytes that follow the subaddress on I2C. Length = a multiple of the word size of that region (param 4, program 5, a register = its own width). For a read: `values.Length` = number of bytes to read. |
| `mode` (int) | `1` = **safeload**; `0` or `3` = normal write; `-1` = Readback packs (normal write) |
| `read` (bool) | `true` = this pack is a read (inside `ReadWrite`) |
| `status` | Set `ComStatus.Sent` after a successful read |
| `sender` | The algorithm/cell that sent it. Only for logging (cell name). |

Some packs are of type `FixInt32Package` (a subclass). It has a `Values` (byte[]) property, and `TruncatedValue` (double) converts the bytes to the number SigmaStudio displays.

`PackageReturn` fields used: `Name`, `ReadAddress`, `ReturnData` (Array: `double[]` or `byte[]`), `ReturnBytes`.

L2 primitives (see [02](02-link-protocol.md)): `WRITE(dev, addr, bytes)`, `READ(dev, addr, n) → bytes`. `dev` = the ADAU's 7-bit address, default `0x34`. In this section `WRITE(addr, …)` omits `dev`.

### 6.1 `Write(Package pack)`: one pack

```
if pack.mode == 1:       Safeload([pack])                       // §6.5
else:                    WriteSplit(pack.address, pack.values)  // §6.6
return true only if every L2 op returned OK
```

Used mainly for **Link-Compile-Download**. SigmaStudio calls `Write(Package)` several times in a row (expected order, see L3 §5.5, **Q5**):
1. CoreRegister
2. Program Data (up to 5120 B)
3. Param (up to 4096 B)
4. HWConFiguration (24 B)

The plugin **does not interpret** `parameterName` to decide what to write. Address + data are enough. `parameterName` is only for logging.

### 6.2 `Write(Package[] packs)`: a list (live tuning)

Go through **in order**:
- Accumulate consecutive packs with `mode == 1` into `group`.
- When `group` has 5 packs, or you hit a pack with `mode != 1`, or you reach the end of the array: `Safeload(group)` and clear `group`.
- A pack with `mode != 1` → `WriteSplit` **after** flushing the pending group (keeps the order, D8).
- Stop at the first error and return `false`.

### 6.3 `Read(Package pack)`: read (async callback model)

Behaviour proven in the earlier plugin:

1. **Return immediately** `new PackageReturn()` (empty).
2. Put the read job on the transport's queue (same FIFO as writes). When it is done:

```
bytes = ReadSplit(pack.address, pack.values.Length)                                   // §6.6
Mask28(pack.address, bytes)                                                           // §6.7
ret = new PackageReturn { Name = pack.parameterName, ReadAddress = pack.address }
pack.status = ComStatus.Sent
if pack is FixInt32Package f:  f.Values = bytes;  ret.ReturnData = new double[] { f.TruncatedValue }
else:                          pack.values = bytes; ret.ReturnData = bytes; ret.ReturnBytes = bytes
callback(null, new AsyncReadArgs(pack, ret))
on error/timeout: callback(null, new AsyncReadArgs(null, null))
```

`callback` = the multicast of the handlers registered through `RegisterAsyncReadCallback`. **Call it via `ThreadPool.QueueUserWorkItem`, NOT on the worker thread.** If the handler calls `Write`/`ReadWrite` in turn, it would wait on the very worker that is running the callback, which deadlocks. (The earlier plugin also called the callback outside the I/O thread, from an async continuation.)

**(Q3)** It is unknown whether SigmaStudio reads the return value. v1 keeps "empty return + callback" (proven).

### 6.4 `ReadWrite(Package[] packs)`: Readback (write then read)

Readback on the ADAU1701:
1. **Write** the program step / register to be captured into the Data Capture register (`0x081A`/`0x081B`).
2. **Read** 3 bytes back from that same register (L3 §5.4).

SigmaStudio puts both steps in one array: pack `read == false` = write, pack `read == true` = read.

**Synchronous** (done on the worker, the caller waits for completion):

```
reads = list
for pack in packs (in order):
    if !pack.read:
        if pack.mode == 1: Safeload([pack]) else WriteSplit(pack.address, pack.values)
    else:
        bytes = ReadSplit(pack.address, pack.values.Length); Mask28(pack.address, bytes)
        if pack is FixInt32Package f: f.Values = bytes else pack.values = bytes
        pack.status = ComStatus.Sent
error → log + return null
build PackageReturn (below) and return it
```

**Verified with SigmaStudio 4.7 (Q2, 2026-12-15).** One Readback cell = **2 packs**, both `mode = -1`, `readwrite = true`, `sender = ReadBackAlg`:

| # | Type | read | address | values |
|---|---|---|---|---|
| 0 | `Package` | false | `0x081A` | 2 B capture setting (e.g. `00 6E`) |
| 1 | `FixInt32Package` | true | `0x081A` | 3 B placeholder → filled with the captured value |

**The cell only updates through the `IAsyncRead` callback**, not from the return value. A `ReadWrite` that only returns a `PackageReturn` leaves the cell waiting forever. So, after the synchronous ops:
- for every read pack: build its `PackageReturn` exactly as in §6.3 (`ReturnData = new double[] { f.TruncatedValue }`), then `callback(null, new AsyncReadArgs(pack, ret))` (via the ThreadPool);
- on any error: `callback(null, new AsyncReadArgs(null, null))`, return `null`;
- return the last read pack's `PackageReturn`.

The captured 3 bytes are the top 24 bits of the 28-bit value (5.19): DC = 0.5 (`0x00400000`) reads back `04 00 00`. `FixInt32Package.TruncatedValue` converts it (Q7: check the value shown in the cell).

> Note on the earlier plugin: its `ReadWrite` returned at the first read pack (skipping later packs), returned an **empty** result (because its Read was async), and still called `base.ReadWrite` after the loop (risk of writing twice). **Do not** copy that pattern.

### 6.5 `Safeload(group)`: 1 to 5 params

`group` = 1..5 packs with `mode == 1`, each with `address` in Param RAM and `values` of 1..5 bytes (normally 4). Sequence (detailed in L3 §5.3):

```
for i in 0 .. n-1:
    WRITE(0x0815 + i, BE16(group[i].address))          // slot address, 2 B
    WRITE(0x0810 + i, LeftPad5(group[i].values))       // slot data, 5 B (pad 0x00 on the left)
cc = READ(0x081C, 2)                                    // core control (reads back the last value written)
WRITE(0x081C, cc | 0x0020)                              // IST = initiate safeload transfer
```

- Cost: `2n + 2` RTs (≤ 12). At ~1–2 ms/RT → ~12–25 ms per group of 5.
- `cc` is 2 bytes big-endian, so IST is set by `cc[1] |= 0x20`.
- The next safeload must start **at least 1 audio sample** after IST (≈ 21 µs @ 48 kHz). The very next RT is already longer than that, so no extra delay is needed.
- If `values.Length > 5` or the address is outside Param RAM: log, and fall back to a normal `WriteSplit` (not atomic, but nothing is lost).

### 6.6 `WriteSplit(addr, data)` / `ReadSplit(addr, n)`

- If `3 + data.Length ≤ MAX_PAYLOAD` (from HELLO, v1 = 8192): a single `WRITE(addr, data)`. With the ADAU1701 this is always the case (largest block = Program RAM 5120 B).
- Otherwise split **on word boundaries**: word = 4 B if `addr < 0x0400`, 5 B if `0x0400 ≤ addr < 0x0800`. Chunk size = `floor((MAX_PAYLOAD − 3) / word) × word`. Every following chunk gets `addr += bytes_already_sent / word`. The register area (`≥ 0x0800`) is never split; if it is too large, it is an error.
- `ReadSplit(addr, n)` works the same way. A single READ if `n ≤ MAX_PAYLOAD − 1`, otherwise split on words (chunk = `floor((MAX_PAYLOAD − 1) / word) × word`) and join the results. With the ADAU1701 a read is never larger than 5120 B, so in practice it is never split.
- A `mode` value other than 0, 1 or 3 is treated as a normal write (and logged once).

### 6.7 `Mask28(addr, bytes)`

For each 4-byte word that lies **in Param RAM** (word address `addr + k < 0x0400`): `bytes[4k] &= 0x0F` (L3 §4.3). Words in Program RAM and registers are left untouched. If `addr < 0x0400` and `bytes.Length % 4 != 0`: don't mask, log a warning.

## 7. Transport (plugin side)

- **One worker thread + one FIFO queue** for every L2 op. This guarantees order between async `Read` and synchronous `Write`/`ReadWrite`.
  - `Write`/`ReadWrite`: put a job on the queue and **wait** for it to finish (timeout = sum of the RT timeouts + margin).
  - `Read`: queue it and return immediately.
- Only **one request in flight** at a time (L2 D4).
- Retry policy: see L2 §6 (once, for every error except `0x01`/`0x02`).
- Device detection, HELLO, and opening the port with **DTR/RTS held off**: see L2 §7.
- When the COM port is lost (`IOException`, `UnauthorizedAccessException`, the port disappears):
  1. Fail every queued job: `Write` → false; `Read` → failure callback.
  2. `ConnectionChanged(false, "")`.
  3. Go back to scanning.

## 8. Logging (required in v1)

Write to a text file next to the DLL or in `%LOCALAPPDATA%\SigLink\log.txt`, plus `Debug.WriteLine`.

- **The first time** each pair (method, `parameterName`, pack type) is seen: log the full pack details (index, type, name, address hex, len, read, mode, first 16 bytes). This is how Q2/Q3/Q5/Q6 get answered.
- Every L2 error: the command, the address, the status code.
- Connect/disconnect events (port, fw version).
- `Read(Package[])` and any unexpected call: log `"UNSUPPORTED <method> n=<len>"`.
