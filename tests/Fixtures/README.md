# Independent capture examples

`SerialCases.json` is a synthetic oracle for Q01–Q08. Each scenario starts from a fresh session with a 1 kHz monotonic clock. Times are offsets in milliseconds, IDs and bytes are hexadecimal, and all rate expectations use a 250,000 bit/s bus. For Q01 inject one fault at a time. Q04 partitions the one packet into each prefix and suffix in separate runs. Q05 concatenates the packets in order.

Use heading 15 as `AA E8 0F 12 F1 09 01 10 27 FF 7F FF 7F FC 55`. The expected PGN is 127250, source 15, reference true, angle 1 radian. Replace 0F with 23 for source 35. The Q06 load estimate uses 158 bits per eight-byte extended data frame. Q08 injects the selected frame before freezing.

ProtocolTests.Run() exercises frame-level and semantic expectations with hand-authored bytes. The JSON is reusable input for serial, fault injection, UI and integration tests. It is not a recording of an actual adapter.
