# M3 and M4 · From raw frames to devices and values

[Board](board.md) · [Interfaces](contracts.md) · [Verification](verification.md)

Use independent synthetic messages to develop decoders while transport work proceeds. Only P07 decides the processing order. Only P01 writes the shared catalog. A decoder owner can put a proposed definition and its example in their own test area, then request the lead's review.

## M3 · Passive device inventory

### P01

**Create a versioned offline catalog.** Start with the [existing table](../../NMEA2000Diagnostics.ps1#L399). Add definitions for the seven management PGNs and 13 measurements below, including transport kind, length/variant constraints, field units, scaling, validity and instance metadata. Add manufacturer, device class and class-specific function tables. Support unknown codes and manufacturer-specific variants.

Evaluate a pinned version of the [CANboat database](https://canboat.github.io/canboat/canboat.html) against independent vectors. Record source, version, provenance, applicable license, notices and uncertain definitions. Do not fetch definitions at startup. Deliver a deterministic generator or small reviewed C# tables for offline inclusion.

**Pass** when generation is repeatable, known labels are preserved, bad bit ranges or duplicate conflicting keys fail validation, unknown codes remain numeric, and unresolved vendor variants stay raw. Distinguish an on-demand PGN from one with a verified interval.

### P02

**Implement fast-packet assembly.** Accept explicitly classified frames. Track session, address binding, destination, PGN and sequence. Enforce declared length and fragment order. Expire unfinished transfers on monotonic ticks. Define behavior for a repeated identical fragment, conflicting duplicate, new first frame, missing fragment, out-of-order arrival, reuse, final padding, elapsed timeout and capacity eviction.

**Pass** two interleaved product messages, including the same PGN from different sources. Each completed message has exact owned bytes and precise contributing frame references. A broken transfer produces one explainable observation and no partial product update. A capture gap or binding change prevents cross-boundary joins.

### P03

**Observe ISO transport passively.** Build a separate state machine for connection management and data transfer. Track announced target PGN, sender, receiver, expected bytes, packet counts, connection direction and session. Support observed broadcast and directed exchanges, acknowledgements and aborts with explicit handling of missing context. Never send a response. Use fixture-specific descriptors while P01 is in progress.

**Pass** completed broadcast, directed conversation, abort, orphan data, unexpected sequence, replacement, oversize announcement, duplicate and timeout cases. Bound allocation before trusting lengths. Count underlying CAN traffic once and issue one completed target message per successful transfer.

### P04

**Decode management messages.** Work from complete synthetic bytes. Return typed events for 60928 NAME, 126993 heartbeat, 126996 product, 126998 installation/configuration, 126464 transmit/receive lists, 59904 requests and 59392 acknowledgements. Preserve raw identity, lower/upper instance fields, system instance, manufacturer, device class/function, industry and arbitrary-address capability. Validate lengths and direction flags, string encoding, termination and padding.

**Pass** known and unknown manufacturer values, high-bit NAME, identical names at two addresses, short and malformed claims, truncated product strings, separate advertised lists, a missing optional field and an acknowledgement referring to a requested PGN. Invalid fields never replace valid metadata silently.

### P05

**Implement device tracking.** Consume synthetic claim, traffic and product events. Maintain NAME-to-history and address-to-current-binding indexes with a separate binding epoch. A source may appear before its claim. Distinguish confirmed identity, provisional source, address reuse and possible competing claims. Track last actual traffic, last claim, observed PGNs and advertised lists independently. Treat special non-claimable addresses according to the verified protocol.

**Pass** Q12, including a restart or new session. One moving NAME has one present identity and preserved history. A later owner of its address receives no previous product, statistics or user label. Keep unmatched traffic visible.

### P06

**Build the inventory and details pane.** Start with snapshots. Display manufacturer, model, serial, firmware, installation label, class/function, instances, address, NAME, first and last seen, claim age and current status. Show unknown, stale and provisional explicitly. Show address history, PGNs advertised versus observed, relevant findings and a shortcut to filtered frames. Preserve inspection by identity when an address changes.

**Pass** a fixture with an unclaimed device, incomplete product information, two names at one address and one moved name. Show both uncertainty and underlying evidence. A profile label must never overwrite reported metadata.

### P07

**Compose the ordered analysis route.** Analyze only eligible extended data frames. Keep raw header counts independent of semantic acceptance. Classify declared single-frame, fast-packet, ISO control/data and unknown traffic. Avoid guessing from payload bytes. Feed complete messages to registered decoders, then the registry and downstream observers. Reset affected transfer keys immediately on gaps, reassignment, disconnect or seek. Supply the shared analysis factory for R02 and the lead.

**Pass** Q04–Q05 and Q12–Q13. An unsupported PGN remains inspectable. A decoder exception cannot change the recording. Count raw frames, completed messages and failed transfers independently. Verify live-shaped and replay-shaped inputs reach identical analysis snapshots for equal observations.

### G03

**Deliver the integrated inventory.** Register the catalog, observers and inventory. Remove the temporary M1 mapper and any duplicated fallback implementations. Run the compatibility fixtures and compare an interleaved multi-frame recording to independent expected device rows. Demonstrate a NAME moving, an unresolved conflict, one missing product fragment, successful retransmission and an unidentified source. Confirm no outbound application messages and that a fresh offline PC needs no catalog download.

## M4 · Sensor interpretation

### V01

**Build a common field reader.** Use verified definitions for endianness, bit ranges, scaling, offset, signed conversion and per-field unavailable/error encodings. Return raw bits, bit span, canonical units, reference and validity. A truncated value yields an explicit outcome. A zero value remains valid when permitted. Keep display preferences out of decoding.

**Pass** fixed independent examples spanning byte boundaries, signed negative, reserved, unavailable, error, zero, extreme valid, unknown enum and truncated fields. Require explicit expected numbers and units with a tolerance derived from field resolution. Invalid samples never enter trends or extrema as zero.

### V02

**Navigation and GNSS.** Implement 127250 vessel heading, 128259 speed, 128267 depth, 129025 rapid position, 129026 COG/SOG and 129029 GNSS position. Keep heading references, speed types, depth and offset, fix quality and source distinct. Represent missing optional information separately.

**Pass** at least one successful and one unavailable, malformed or boundary case per PGN. Include negative coordinates, angular wrap, valid zero speed, signed depth offset, differing reference types and a complete multi-frame GNSS fixture.

### V03

**Machinery and power.** Implement 127488 rapid engine parameters, 127489 dynamic engine parameters, 127505 fluid level and 127508 battery status. Preserve engine, tank and battery instances. Include supported status flags, fluid type, supply voltage and signed current. Mark unsupported flags as raw.

**Pass** two engines, separate tank types, battery charge and discharge, unavailable voltage and truncated dynamic data. No value leaks from one instance to the next. Test conversion independently from presentation.

### V04

**Environment.** Implement 130306 wind data, 130312 temperature and 130314 actual pressure. Preserve references, sensor location/type, instance and raw units. Round only for display. Ensure a missing field still permits independently valid fields.

**Pass** apparent versus true wind, direction spanning north, two temperature sources, temperature unit conversion and unavailable pressure. Preserve zero wind as distinct from missing data.

### V05

**Build Live Data and a field inspector.** Use fixture values before the decoder set is available. Key rows by device, stream, instance and field. Provide selectable units, last valid value with age, current validity, min/max since clear, raw and decoded display, and evidence navigation down to field bytes. Offer a plot action that becomes available when R04 is registered.

**Pass** unit changes without reinterpreting prior data, distinct sensor instances, stale and unavailable samples, expiry of underlying frames, correct reset behavior and locale-specific display. A previous valid measurement must never appear current after invalid input.

### G04

**Deliver the first 13 sensor PGNs.** Register independent decoders in the shared route. Check the catalog list against actual decoder registrations. Run Q13–Q14 including unknown and proprietary frames. Verify one example from each group from serial bytes to visible units, field evidence and untouched CSV. Publish a local coverage table listing decoded, partially decoded and unsupported fields with each build.
