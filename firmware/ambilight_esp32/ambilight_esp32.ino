/*
  Ambilight-Empfaenger fuer ESP32 (AZ-Delivery Dev Kit C V2)

  Nimmt fertige LED-Farben per USB entgegen und gibt sie sofort an den
  WS2812B-Streifen weiter. Empfang und LED-Ausgabe laufen gleichzeitig.
  WLAN und Bluetooth werden nicht gestartet.

  Datenpaket vom PC:
    0xA5 0x5A | Typ | Nummer | Laenge (2 Byte, niedriges zuerst) | Daten | CRC16 (2 Byte)
    Die CRC16-CCITT (Start 0xFFFF) geht ueber Typ bis Ende der Daten.
    Typ 1 = Farben, je LED drei Byte: Rot, Gruen, Blau
    Typ 2 = Info-Anfrage, Antwort ist eine Textzeile

  Antwort auf jedes angezeigte Farbpaket:
    0xA5 0x4B | Nummer | 1, wenn die Helligkeit wegen des Stromlimits gesenkt wurde
*/

//---------------------- EINSTELLUNGEN ----------------------
constexpr uint8_t  LED_PIN = 13;              // Datenleitung (gruener Draht) an G13
constexpr uint32_t BAUD_RATE = 921600;        // Maximum des CP2102 laut Datenblatt
constexpr uint16_t MAX_LEDS = 300;            // Obergrenze, die echte Anzahl kommt vom PC
constexpr uint32_t CURRENT_LIMIT_MA = 2500;   // Netzteil liefert 3 A: nicht hoeher stellen!
constexpr uint32_t OFF_AFTER_MS = 3000;       // LEDs aus, wenn so lange nichts vom PC kommt
//-----------------------------------------------------------

constexpr uint8_t  FIRMWARE_VERSION = 2;
constexpr uint32_t CHANNEL_MA = 20;           // Strom je Farbkanal bei voller Helligkeit
constexpr uint32_t IDLE_MA = 1;               // Ruhestrom je LED
constexpr uint32_t RMT_HZ = 20000000;         // 1 Tick = 50 ns
constexpr uint32_t LED_US = 30;               // Sendedauer je LED
constexpr uint32_t RESET_US = 300;            // Pause, damit der Streifen die Farben uebernimmt
constexpr uint32_t PACKET_TIMEOUT_MS = 50;    // abgebrochene Pakete verwerfen

constexpr uint8_t TYPE_COLORS = 1;
constexpr uint8_t TYPE_INFO = 2;

static uint8_t rxData[MAX_LEDS * 3];          // wird gerade empfangen
static uint8_t frameData[MAX_LEDS * 3];       // vollstaendig, wartet auf Ausgabe
static rmt_data_t symbols[MAX_LEDS * 24];     // Signal fuer den Streifen

static uint16_t frameLeds = 0;
static uint8_t  frameSeq = 0;
static bool     framePending = false;

static uint16_t shownLeds = 0;
static bool     ledsLit = false;
static uint32_t lastFrameMs = 0;
static uint32_t txStartUs = 0;
static uint32_t txBusyUs = 0;

static uint32_t countShown = 0;
static uint32_t countReplaced = 0;
static uint32_t countErrors = 0;

enum class Rx : uint8_t { Magic1, Magic2, Type, Seq, LenLow, LenHigh, Data, CrcLow, CrcHigh };
static Rx       rxState = Rx::Magic1;
static uint8_t  rxType = 0;
static uint8_t  rxSeq = 0;
static uint16_t rxLen = 0;
static uint16_t rxPos = 0;
static uint16_t rxCrc = 0;
static uint8_t  rxCrcLow = 0;
static uint32_t rxLastMs = 0;

static inline uint16_t crcUpdate(uint16_t crc, uint8_t value) {
  crc ^= static_cast<uint16_t>(value) << 8;
  for (uint8_t bit = 0; bit < 8; bit++) {
    crc = (crc & 0x8000) ? static_cast<uint16_t>((crc << 1) ^ 0x1021) : static_cast<uint16_t>(crc << 1);
  }
  return crc;
}

static void sendInfo() {
  char line[160];
  int length = snprintf(line, sizeof(line) - 2, "AMBI;fw=%u;maxleds=%u;limit=%lu;shown=%lu;replaced=%lu;errors=%lu",
                        FIRMWARE_VERSION, MAX_LEDS, (unsigned long)CURRENT_LIMIT_MA,
                        (unsigned long)countShown, (unsigned long)countReplaced, (unsigned long)countErrors);
  // Ist die Antwort genau 64 Byte lang (ein volles USB-Paket), haelt Windows sie zurueck,
  // bis weitere Daten kommen. Ein zusaetzliches Leerzeichen verhindert das.
  if ((length + 1) % 64 == 0) line[length++] = ' ';
  line[length++] = '\n';
  Serial.write(reinterpret_cast<const uint8_t *>(line), length);
}

static void packetComplete() {
  if (rxType == TYPE_INFO) {
    sendInfo();
    return;
  }
  // Liegt noch ein altes Bild bereit, ersetzt das neue es. So staut sich nichts auf.
  if (framePending) countReplaced++;
  memcpy(frameData, rxData, rxLen);
  frameLeds = rxLen / 3;
  frameSeq = rxSeq;
  framePending = true;
}

static bool headerValid() {
  if (rxType == TYPE_INFO) return rxLen == 0;
  return rxType == TYPE_COLORS && rxLen > 0 && rxLen <= sizeof(rxData) && rxLen % 3 == 0;
}

static void handleByte(uint8_t value) {
  switch (rxState) {
    case Rx::Magic1:
      if (value == 0xA5) rxState = Rx::Magic2;
      return;
    case Rx::Magic2:
      if (value == 0x5A) {
        rxCrc = 0xFFFF;
        rxState = Rx::Type;
      } else if (value != 0xA5) {
        rxState = Rx::Magic1;
      }
      return;
    case Rx::Type:
      rxType = value;
      rxCrc = crcUpdate(rxCrc, value);
      rxState = Rx::Seq;
      return;
    case Rx::Seq:
      rxSeq = value;
      rxCrc = crcUpdate(rxCrc, value);
      rxState = Rx::LenLow;
      return;
    case Rx::LenLow:
      rxLen = value;
      rxCrc = crcUpdate(rxCrc, value);
      rxState = Rx::LenHigh;
      return;
    case Rx::LenHigh:
      rxLen |= static_cast<uint16_t>(value) << 8;
      rxCrc = crcUpdate(rxCrc, value);
      rxPos = 0;
      if (!headerValid()) {
        countErrors++;
        rxState = Rx::Magic1;
      } else {
        rxState = rxLen > 0 ? Rx::Data : Rx::CrcLow;
      }
      return;
    case Rx::Data:
      rxData[rxPos++] = value;
      rxCrc = crcUpdate(rxCrc, value);
      if (rxPos == rxLen) rxState = Rx::CrcLow;
      return;
    case Rx::CrcLow:
      rxCrcLow = value;
      rxState = Rx::CrcHigh;
      return;
    case Rx::CrcHigh:
      rxState = Rx::Magic1;
      if (rxCrc == (static_cast<uint16_t>(value) << 8 | rxCrcLow)) {
        packetComplete();
      } else {
        countErrors++;
      }
      return;
  }
}

static void readSerial() {
  uint8_t chunk[256];
  const int available = Serial.available();
  if (available <= 0) {
    if (rxState != Rx::Magic1 && millis() - rxLastMs > PACKET_TIMEOUT_MS) {
      rxState = Rx::Magic1;
      countErrors++;
    }
    return;
  }
  const size_t count = Serial.read(chunk, min<size_t>(available, sizeof(chunk)));
  rxLastMs = millis();
  for (size_t i = 0; i < count; i++) handleByte(chunk[i]);
}

static inline bool stripReady() {
  return micros() - txStartUs >= txBusyUs && rmtTransmitCompleted(LED_PIN);
}

static inline rmt_data_t *encodeByte(rmt_data_t *out, uint8_t value) {
  for (uint8_t mask = 0x80; mask; mask >>= 1, out++) {
    const bool one = value & mask;
    out->level0 = 1;
    out->duration0 = one ? 16 : 7;   // 0,80 us oder 0,35 us an
    out->level1 = 0;
    out->duration1 = one ? 9 : 18;   // 0,45 us oder 0,90 us aus
  }
  return out;
}

// Gibt zurueck, ob die Helligkeit wegen des Stromlimits gesenkt wurde.
static bool writeStrip(const uint8_t *rgb, uint16_t leds) {
  uint32_t sum = 0;
  for (uint32_t i = 0; i < leds * 3u; i++) sum += rgb[i];

  const uint32_t idleMa = leds * IDLE_MA;
  const uint32_t budgetMa = CURRENT_LIMIT_MA > idleMa ? CURRENT_LIMIT_MA - idleMa : 0;
  const uint32_t colorMa = sum * CHANNEL_MA / 255;
  const bool limited = colorMa > budgetMa;
  const uint32_t scale = limited ? budgetMa * 256 / colorMa : 256;

  rmt_data_t *out = symbols;
  for (uint16_t led = 0; led < leds; led++, rgb += 3) {
    out = encodeByte(out, rgb[1] * scale >> 8);   // Der Streifen erwartet Gruen, Rot, Blau
    out = encodeByte(out, rgb[0] * scale >> 8);
    out = encodeByte(out, rgb[2] * scale >> 8);
  }

  txStartUs = micros();
  txBusyUs = leds * LED_US + RESET_US;
  rmtWriteAsync(LED_PIN, symbols, leds * 24u);
  return limited;
}

static void showFrame() {
  // Wird die LED-Anzahl kleiner, muessen die uebrigen LEDs einmal ausgeschaltet werden.
  uint16_t leds = frameLeds;
  if (shownLeds > leds) {
    memset(frameData + leds * 3, 0, (shownLeds - leds) * 3);
    leds = shownLeds;
  }
  const bool limited = writeStrip(frameData, leds);
  shownLeds = frameLeds;
  framePending = false;
  ledsLit = true;
  lastFrameMs = millis();
  countShown++;

  const uint8_t reply[] = { 0xA5, 0x4B, frameSeq, static_cast<uint8_t>(limited) };
  Serial.write(reply, sizeof(reply));
}

static void switchOff(uint16_t leds) {
  memset(frameData, 0, leds * 3u);
  writeStrip(frameData, leds);
  ledsLit = false;
}

void setup() {
  Serial.setRxBufferSize(4096);
  Serial.begin(BAUD_RATE);

  // Alle acht Speicherbloecke: So bleibt das LED-Signal auch bei vollem USB-Verkehr stabil.
  if (!rmtInit(LED_PIN, RMT_TX_MODE, RMT_MEM_NUM_BLOCKS_8, RMT_HZ)) {
    while (true) {
      Serial.println("AMBI;error=rmt");
      delay(1000);
    }
  }
  rmtSetEOT(LED_PIN, LOW);
  switchOff(MAX_LEDS);
  sendInfo();
}

void loop() {
  readSerial();
  if (framePending && stripReady()) showFrame();
  if (ledsLit && !framePending && millis() - lastFrameMs > OFF_AFTER_MS && stripReady()) switchOff(shownLeds);
}
