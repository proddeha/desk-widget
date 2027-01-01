/*
  Desk controller για SONGMICS LSD026 (μονό μοτέρ, αισθητήρας hall H1/H2)
  Έκδοση 3: οδηγός μοτέρ Cytron MD13S + 2 κουμπιά + έλεγχος από το κινητό (WiFi)
  -------------------------------------------------------------------------
  Κουμπιά στο γραφείο:
    - ▲/▼ σύντομο πάτημα = πάει μέχρι το όριο, ξανά πάτημα = στοπ
    - ▲/▼ κράτημα        = κινείται όσο κρατάς
    - ▲+▼ μαζί 5 s        = όριο ύψους στο τωρινό σημείο
    - "rSt" στην οθόνη    = πάτα ▼, κατεβαίνει μέχρι κάτω για να βρει το μηδέν
  Κινητό (browser, χωρίς εφαρμογή):
    - ύψος, ▲/▼ (κινείται όσο κρατάς το δάχτυλο), ΣΤΟΠ
    - 4 μνήμες (πήγαινε / αποθήκευσε), κλείδωμα, αντιστροφή φοράς, ευαισθησία
    - γράψε το WiFi του σπιτιού στο αρχείο wifi_config.h πριν το Upload,
      και άνοιξε http://grafeio.local από το κινητό (στο WiFi του σπιτιού)
    - μόνο αν δεν βρει το WiFi του σπιτιού: ανοίγει δικό του δίκτυο "Grafeio"
  Προστασίες:
    - Σύγκρουση: απότομη πτώση ταχύτητας → στοπ και μικρή επιστροφή (E05)
    - Κόλλημα: ρεύμα στο μοτέρ χωρίς παλμούς hall → στοπ (E15)
    - Κύκλος λειτουργίας 2 λεπτά ON / 18 OFF (HOt)
    - Κίνηση από το κινητό σταματάει μόνη της αν χαθεί η σύνδεση
  Ρυθμίσεις και από Serial Monitor (115200), γράψε "help".

  Πλακέτα: ESP32 DevKitC (ESP32-WROOM-32). Arduino-ESP32 core 3.x.
  Βιβλιοθήκη: "TM1637" του Avishay Orpaz.
  Δεν έχει δοκιμαστεί σε πραγματικό γραφείο: ακολούθησε τον οδηγό συναρμολόγησης.
*/

#include <Arduino.h>
#include <Preferences.h>
#include <TM1637Display.h>
#include <WiFi.h>
#include <WebServer.h>
#include <ESPmDNS.h>
#include <soc/soc.h>
#include <soc/gpio_reg.h>

// ======================= Pins (όπως στον οδηγό) =======================
constexpr int PIN_PWM    = 25;  // MD13S PWM (ταχύτητα)
constexpr int PIN_DIR    = 26;  // MD13S DIR (φορά)
constexpr int PIN_H1     = 19;  // hall H1 (η ISR διαβάζει απευθείας τα bit 19/18)
constexpr int PIN_H2     = 18;  // hall H2
constexpr int PIN_B_UP   = 32;  // κουμπί ▲ (το άλλο ποδαράκι στο GND)
constexpr int PIN_B_DOWN = 33;  // κουμπί ▼ (το άλλο ποδαράκι στο GND)
constexpr int PIN_TM_CLK = 22;
constexpr int PIN_TM_DIO = 21;
constexpr int PIN_BUZZ   = 13;  // προαιρετικό, μπορεί να μείνει ασύνδετο

// ======== ΤΟ WiFi ΤΟΥ ΣΠΙΤΙΟΥ ΣΟΥ (πριν το Upload) ========
#include "wifi_config.h"   // οι κωδικοί, σε ξεχωριστό αρχείο: αντέγραψε το wifi_config.example.h
// ======================================================================

// Τα μηνύματα στον Serial Monitor είναι στα αγγλικά. Ελληνικά: βάλε #define DESK_GREEK στο wifi_config.h
#ifdef DESK_GREEK
  #define TR(el, en) el
#else
  #define TR(el, en) en
#endif

const char* AP_SSID = "Grafeio";   // εφεδρικό: ανοίγει μόνο αν δεν βρει το WiFi του σπιτιού
const char* AP_PASS = SETUP_WIFI_PASSWORD;
const char* MDNS_NAME = "grafeio";  // http://grafeio.local

// ======================= Ρυθμίσεις =======================
constexpr uint32_t PWM_FREQ        = 18000;  // MD13S: έως 20 kHz
constexpr uint8_t  PWM_BITS        = 8;
constexpr uint8_t  DUTY_MIN        = 70;
constexpr uint8_t  DUTY_HOMING     = 180;
constexpr uint32_t RAMP_UP_MS      = 400;
constexpr uint32_t RAMP_DOWN_MS    = 150;
constexpr uint32_t START_GRACE_MS  = 600;
constexpr uint32_t STALL_MS        = 400;
constexpr int32_t  WRONG_DIR_PULSES = 40;    // τόσοι παλμοί ανάποδα = ο hall μετράει ανάποδα
constexpr uint32_t BASELINE_MS     = 500;
constexpr uint32_t SPEED_SAMPLE_MS = 100;
constexpr int32_t  REBOUND_MM      = 10;
constexpr int32_t  SLOWDOWN_MM     = 20;
constexpr uint32_t RUN_LIMIT_MS    = 120000;
constexpr float    COOL_RATIO      = 120.0f / 1080.0f;
constexpr uint32_t HOLD_MOVE_MS    = 700;
constexpr uint32_t HOLD_COMBO_MS   = 5000;
constexpr uint32_t DEBOUNCE_MS     = 30;
constexpr uint32_t WEB_HOLD_MS     = 450;    // το κινητό στέλνει "κρατάω" κάθε 150 ms
constexpr uint32_t WIFI_TRY_MS     = 20000;

// Πρέπει να μείνουν εδώ, πριν από την πρώτη συνάρτηση: το Arduino IDE φτιάχνει μόνο του δηλώσεις που τα χρησιμοποιούν
enum Mode { IDLE, MANUAL, TARGET, HOMING, REBOUND };
enum Err  { ERR_NONE = 0, ERR_COLLISION = 5, ERR_STALL = 15 };

struct Config {
  float   pulsesPerMm = 10.0f;
  int32_t minMm       = 720;
  int32_t maxMm       = 1200;
  int32_t limLowMm    = 720;
  int32_t limHighMm   = 1200;
  int32_t memMm[4]    = {-1, -1, -1, -1};
  bool    motorInvert = false;
  bool    hallInvert  = false;
  bool    homed       = false;
  int32_t savedPos    = 0;
  uint8_t sens        = 5;      // σύγκρουση 0 (κλειστή) .. 8
  bool    inches      = false;
  bool    locked      = false;
  bool    inMotion    = false;
  char    ssid[33]    = "";
  char    pass[65]    = "";
} cfg;

Preferences prefs;
void saveConfig() { prefs.putBytes("cfg3", &cfg, sizeof(cfg)); }
void loadConfig() {
  if (prefs.getBytesLength("cfg3") == sizeof(cfg)) prefs.getBytes("cfg3", &cfg, sizeof(cfg));
}

// ======================= Hall =======================
volatile int32_t  gRaw = 0;
volatile uint32_t gLastPulseMs = 0;
volatile uint8_t  gQ = 0;
portMUX_TYPE gMux = portMUX_INITIALIZER_UNLOCKED;
static const int8_t QT[16] = {0, -1, 1, 0, 1, 0, 0, -1, -1, 0, 0, 1, 0, 1, -1, 0};

void IRAM_ATTR hallIsr() {
  uint32_t in = REG_READ(GPIO_IN_REG);
  uint8_t cur = ((in >> 19) & 1) | (((in >> 18) & 1) << 1);
  portENTER_CRITICAL_ISR(&gMux);
  gRaw += QT[(gQ << 2) | cur];
  gQ = cur;
  gLastPulseMs = millis();
  portEXIT_CRITICAL_ISR(&gMux);
}
int32_t readPos() {
  portENTER_CRITICAL(&gMux); int32_t r = gRaw; portEXIT_CRITICAL(&gMux);
  return cfg.hallInvert ? -r : r;
}
void writePos(int32_t p) {
  portENTER_CRITICAL(&gMux); gRaw = cfg.hallInvert ? -p : p; portEXIT_CRITICAL(&gMux);
}
uint32_t lastPulseMs() {
  portENTER_CRITICAL(&gMux); uint32_t t = gLastPulseMs; portEXIT_CRITICAL(&gMux);
  return t;
}
int32_t mmToPos(float mm) { return (int32_t)lroundf((mm - cfg.minMm) * cfg.pulsesPerMm); }
float   posToMm(int32_t p) { return cfg.minMm + p / cfg.pulsesPerMm; }

// ======================= Οθόνη =======================
// Η TM1637 που αγοράσαμε έχει άνω-κάτω τελεία (ρολόι), όχι υποδιαστολή:
// δείχνουμε ακέραια εκατοστά (π.χ. " 73") ή ίντσες.
TM1637Display disp(PIN_TM_CLK, PIN_TM_DIO);
constexpr uint8_t L_E = SEG_A | SEG_D | SEG_E | SEG_F | SEG_G;
constexpr uint8_t L_H = SEG_B | SEG_C | SEG_E | SEG_F | SEG_G;
constexpr uint8_t L_O = SEG_A | SEG_B | SEG_C | SEG_D | SEG_E | SEG_F;
constexpr uint8_t L_t = SEG_D | SEG_E | SEG_F | SEG_G;
constexpr uint8_t L_L = SEG_D | SEG_E | SEG_F;
constexpr uint8_t L_C = SEG_A | SEG_D | SEG_E | SEG_F;
constexpr uint8_t L_r = SEG_E | SEG_G;
constexpr uint8_t L_S = SEG_A | SEG_C | SEG_D | SEG_F | SEG_G;
constexpr uint8_t L_i = SEG_C;
constexpr uint8_t L_n = SEG_C | SEG_E | SEG_G;
constexpr uint8_t L_u = SEG_C | SEG_D | SEG_E;
constexpr uint8_t L_DASH = SEG_G;

uint8_t  msg[4];
uint32_t msgUntil = 0;
void showMsg(uint8_t a, uint8_t b, uint8_t c, uint8_t d, uint32_t ms) {
  msg[0] = a; msg[1] = b; msg[2] = c; msg[3] = d; msgUntil = millis() + ms;
}
uint32_t beepUntil = 0;
void beep(uint32_t ms = 80) { beepUntil = millis() + ms; digitalWrite(PIN_BUZZ, HIGH); }

// ======================= Κίνηση =======================

struct Motion {
  Mode     mode = IDLE;
  int      dir = 0;
  int32_t  target = 0;
  int32_t  startPos = 0;
  uint32_t startMs = 0;
  bool     stopping = false;
  uint32_t stopMs = 0;
  uint8_t  duty = 0, stopDuty = 0;
  uint32_t lastSampleMs = 0;
  int32_t  lastSamplePos = 0;
  float    speed = 0;
  float    baseSum = 0;
  uint32_t baseN = 0;
  uint8_t  slowCount = 0;
  Mode     after = IDLE;
  int      afterDir = 0;
  bool     fromWeb = false;
  int32_t  bestProg = 0;      // πόσο έχει προχωρήσει προς τη φορά που ζητήσαμε
  uint32_t progMs = 0;        // πότε προχώρησε τελευταία φορά
} mv;

Err      err = ERR_NONE;
bool     hot = false;
float    runAccumMs = 0;
uint32_t lastLoopMs = 0;
uint32_t webHoldMs = 0;
int      pressDir = 0;        // πάτημα στο κινητό/υπολογιστή που κρατιέται τώρα (+1, -1, 0 = κανένα)
uint32_t pressMs = 0;         // πότε ήρθε το τελευταίο του "κρατάω"
bool     pressUsed = false;   // ξεκίνησε ήδη κίνηση με αυτό το πάτημα

// MD13S: PWM low = φρένο, PWM high + DIR = φορά. Καμία εντολή δεν μπορεί να βραχυκυκλώσει.
void motorOut(int dir, uint8_t duty) {
  if (dir == 0 || duty == 0) { ledcWrite(PIN_PWM, 0); return; }
  int phys = cfg.motorInvert ? -dir : dir;
  digitalWrite(PIN_DIR, phys > 0 ? LOW : HIGH);
  ledcWrite(PIN_PWM, duty);
}
int32_t limLowPos()  { return mmToPos(cfg.limLowMm); }
int32_t limHighPos() { return mmToPos(cfg.limHighMm); }

void startMove(int dir, Mode mode, int32_t target = 0) {
  if (hot || dir == 0) return;
  if (mode != HOMING && !cfg.homed) return;
  mv = Motion();
  mv.mode = mode; mv.dir = dir; mv.target = target;
  mv.startPos = readPos(); mv.startMs = mv.progMs = millis();
  mv.lastSampleMs = millis(); mv.lastSamplePos = mv.startPos;
  portENTER_CRITICAL(&gMux); gLastPulseMs = millis(); portEXIT_CRITICAL(&gMux);
  cfg.inMotion = true; saveConfig();
}
void requestStop(Mode then = IDLE, int thenDir = 0) {
  if (mv.mode == IDLE || mv.stopping) return;
  mv.stopping = true; mv.stopMs = millis(); mv.stopDuty = mv.duty;
  mv.after = then; mv.afterDir = thenDir;
}
void hardStop() {
  motorOut(0, 0);
  mv.mode = IDLE; mv.stopping = false; mv.duty = 0;
  cfg.inMotion = false; cfg.savedPos = readPos(); saveConfig();
}
void finishStop() {
  Mode after = mv.after; int afterDir = mv.afterDir;
  hardStop();
  if (after == REBOUND) {
    int32_t p = readPos();
    startMove(afterDir, REBOUND, p + afterDir * (int32_t)(REBOUND_MM * cfg.pulsesPerMm));
  }
}
void raiseError(Err e) { err = e; beep(300); Serial.printf("ERROR E%02d\n", (int)e); }

void goToMm(int32_t mm) {
  int32_t t = mmToPos(mm), p = readPos();
  if (abs(t - p) > cfg.pulsesPerMm * 2) startMove(t > p ? +1 : -1, TARGET, t);
}

// Πόσα ms πέρασαν από το t. Το t μπορεί να είναι 1 ms ΜΕΤΑ το now (παλμός hall ή κουμπί μέσα στο ίδιο loop):
// τότε η σκέτη αφαίρεση θα έβγαζε 4 δισεκατομμύρια και θα έδινε ψεύτικο E15 ή ψεύτικο πάτο.
uint32_t msSince(uint32_t now, uint32_t t) { int32_t d = (int32_t)(now - t); return d > 0 ? (uint32_t)d : 0; }

void updateMotion(uint32_t now) {
  if (mv.mode == IDLE) return;
  uint32_t el = msSince(now, mv.startMs);
  int32_t pos = readPos();

  if (mv.stopping) {
    uint32_t s = msSince(now, mv.stopMs);
    if (s >= RAMP_DOWN_MS) { finishStop(); return; }
    mv.duty = mv.stopDuty * (RAMP_DOWN_MS - s) / RAMP_DOWN_MS;
    motorOut(mv.dir, mv.duty);
    return;
  }

  // κίνηση από το κινητό: αν σταματήσουν τα "κρατάω", στοπ
  if (mv.fromWeb && mv.mode == MANUAL && now - webHoldMs > WEB_HOLD_MS) { requestStop(); return; }

  bool limited = (mv.mode != HOMING);
  int32_t stopAt = mv.dir > 0 ? limHighPos() : limLowPos();
  if (mv.mode == TARGET || mv.mode == REBOUND)
    stopAt = mv.dir > 0 ? min(stopAt, mv.target) : max(stopAt, mv.target);
  int32_t remaining = mv.dir > 0 ? stopAt - pos : pos - stopAt;
  if (limited && remaining <= 0) { requestStop(); return; }

  uint8_t top = (mv.mode == HOMING) ? DUTY_HOMING : 255;
  uint32_t d = el >= RAMP_UP_MS ? top : DUTY_MIN + (top - DUTY_MIN) * el / RAMP_UP_MS;
  int32_t slow = (int32_t)(SLOWDOWN_MM * cfg.pulsesPerMm);
  bool slowing = false;
  if (limited && remaining < slow) {
    uint32_t ds = DUTY_MIN + (top - DUTY_MIN) * remaining / max<int32_t>(slow, 1);
    if (ds < d) { d = ds; slowing = true; }
  }
  mv.duty = (uint8_t)d;
  motorOut(mv.dir, mv.duty);

  if (msSince(now, mv.lastSampleMs) >= SPEED_SAMPLE_MS) {
    float dt = (now - mv.lastSampleMs) / 1000.0f;
    float sp = abs(pos - mv.lastSamplePos) / dt;
    mv.speed = mv.speed * 0.5f + sp * 0.5f;
    mv.lastSampleMs = now; mv.lastSamplePos = pos;
  }

  int32_t prog = mv.dir * (pos - mv.startPos);
  if (prog > mv.bestProg || el < START_GRACE_MS) { mv.bestProg = prog; mv.progMs = now; }

  if (el < START_GRACE_MS) return;

  if (msSince(now, lastPulseMs()) > STALL_MS) {
    if (mv.mode == HOMING) {
      hardStop();
      writePos(0);
      cfg.homed = true; cfg.savedPos = 0; saveConfig();
      Serial.println(TR("Reset: πάτος = 0", "Reset done: bottom = 0"));
      beep(150);
      startMove(+1, REBOUND, (int32_t)(REBOUND_MM * cfg.pulsesPerMm));
    } else {
      hardStop();
      raiseError(ERR_STALL);
    }
    return;
  }

  if (mv.mode == HOMING) {
    int32_t delta = pos - mv.startPos;
    if (abs(delta) > 40 && (delta > 0) != (mv.dir > 0)) {
      cfg.hallInvert = !cfg.hallInvert;
      mv.startPos = readPos();
      Serial.println(TR("Hall: αντέστρεψα τη φορά μέτρησης", "Hall: reversed the counting direction"));
    }
    return;
  }

  // Το ύψος αλλάζει αντίθετα από την εντολή: ο hall μετράει ανάποδα, άρα δεν θα έβρισκε ποτέ όριο ή στόχο.
  // Στοπ, διόρθωση της φοράς μέτρησης, και η επόμενη εντολή δουλεύει κανονικά.
  if (prog < -WRONG_DIR_PULSES) {
    motorOut(0, 0);
    int32_t fixedPos = 2 * mv.startPos - readPos();
    cfg.hallInvert = !cfg.hallInvert;
    writePos(fixedPos);
    hardStop(); beep(300);
    Serial.println(TR("Hall: μετρούσε ανάποδα, το διόρθωσα. Δώσε ξανά την εντολή.", "Hall: it was counting backwards, fixed. Send the command again."));
    return;
  }
  // Έρχονται παλμοί αλλά το ύψος δεν προχωράει (π.χ. βγήκε το H1 ή το H2): στοπ
  if (msSince(now, mv.progMs) > STALL_MS) { hardStop(); raiseError(ERR_STALL); return; }

  if (cfg.sens == 0 || mv.mode == REBOUND || slowing || mv.duty < top) return;
  if (el < START_GRACE_MS + BASELINE_MS) { mv.baseSum += mv.speed; mv.baseN++; return; }
  float base = mv.baseN ? mv.baseSum / mv.baseN : 0;
  float ratio = 0.25f + cfg.sens * 0.06f;   // sens 1 → 31%, sens 8 → 73%
  if (base > 20 && mv.speed < base * ratio) {
    if (++mv.slowCount >= 2) {
      Serial.printf(TR("Σύγκρουση: ταχύτητα %.0f (κανονική %.0f)\n", "Collision: speed %.0f (normal %.0f)\n"), mv.speed, base);
      raiseError(ERR_COLLISION);
      requestStop(REBOUND, -mv.dir);
    }
  } else mv.slowCount = 0;
}

void updateDuty(uint32_t now) {
  uint32_t dt = now - lastLoopMs; lastLoopMs = now;
  if (mv.mode != IDLE) runAccumMs += dt;
  else runAccumMs = max(0.0f, runAccumMs - dt * COOL_RATIO);
  if (!hot && runAccumMs >= RUN_LIMIT_MS) {
    hot = true; requestStop(); beep(300); Serial.println(TR("HOT: περίμενε να κρυώσει", "HOT: wait for the motor to cool down"));
  }
  if (hot && runAccumMs <= 0) { hot = false; beep(); }
}

// ======================= Κουμπιά =======================
// Κάθε κουμπί: το ένα ποδαράκι στο pin, το άλλο στο GND.
// Εσωτερική pull-up: αφημένο = HIGH, πατημένο = LOW.
struct Btn {
  int pin; const char* name;
  bool down = false, raw = false; uint32_t chg = 0, pressMs = 0;
  bool consumed = false, pressedEv = false, releasedEv = false;
};
Btn bUp{PIN_B_UP, "UP"}, bDown{PIN_B_DOWN, "DOWN"};
Btn* btns[] = {&bUp, &bDown};

void readButtons(uint32_t now) {
  for (Btn* b : btns) {
    b->pressedEv = b->releasedEv = false;
    bool r = digitalRead(b->pin) == LOW;
    if (r != b->raw) { b->raw = r; b->chg = now; }
    if (now - b->chg >= DEBOUNCE_MS && r != b->down) {
      b->down = r;
      if (r) { b->pressMs = now; b->consumed = false; b->pressedEv = true; Serial.printf("Button: %s\n", b->name); }
      else   { b->releasedEv = true; }
    }
  }
}
bool anyPressedEv() { for (Btn* b : btns) if (b->pressedEv) return true; return false; }
void consumeAll()   { for (Btn* b : btns) if (b->down) b->consumed = true; }

void handleButtons(uint32_t now) {
  if (anyPressedEv()) {
    if (err != ERR_NONE) { err = ERR_NONE; consumeAll(); return; }
    if (mv.mode != IDLE) { requestStop(); consumeAll(); return; }
  }
  if (cfg.locked) { if (anyPressedEv()) { showMsg(L_L, L_O, L_C, 0, 1000); consumeAll(); } return; }
  if (hot) { if (anyPressedEv()) consumeAll(); return; }

  static uint32_t limDone = 0;
  if (bUp.down && bDown.down) {
    bUp.consumed = bDown.consumed = true;
    uint32_t since = max(bUp.pressMs, bDown.pressMs);
    if (cfg.homed && now - since >= HOLD_COMBO_MS && limDone != since) {
      limDone = since;
      int32_t h = (int32_t)posToMm(readPos());
      if (h <= (cfg.minMm + cfg.maxMm) / 2) cfg.limLowMm = h; else cfg.limHighMm = h;
      saveConfig(); beep(200); showMsg(L_S, L_E, L_t, 0, 1200);
    }
    return;
  }

  if (!cfg.homed) {   // μόνο ▼ για reset
    if (bDown.releasedEv && !bDown.consumed) startMove(-1, HOMING);
    if (bDown.down && !bDown.consumed && now - bDown.pressMs >= HOLD_MOVE_MS) { bDown.consumed = true; startMove(-1, HOMING); }
    return;
  }

  Btn* arrows[2] = {&bUp, &bDown};
  for (int k = 0; k < 2; k++) {
    Btn* b = arrows[k]; int dir = k == 0 ? +1 : -1;
    if (b->releasedEv && !b->consumed)
      startMove(dir, TARGET, dir > 0 ? limHighPos() : limLowPos());
    if (b->down && !b->consumed && now - b->pressMs >= HOLD_MOVE_MS) {
      b->consumed = true; startMove(dir, MANUAL);
    }
  }
  if (mv.mode == MANUAL && !mv.fromWeb && !mv.stopping &&
      ((mv.dir > 0 && !bUp.down) || (mv.dir < 0 && !bDown.down))) requestStop();
}

void updateDisplay(uint32_t now) {
  static uint32_t last = 0;
  if (now - last < 100) return;
  last = now;
  if (now < msgUntil) { disp.setSegments(msg); return; }
  if (err != ERR_NONE) { uint8_t s[4] = {L_E, disp.encodeDigit(err / 10), disp.encodeDigit(err % 10), 0}; disp.setSegments(s); return; }
  if (hot)             { uint8_t s[4] = {L_H, L_O, L_t, 0}; disp.setSegments(s); return; }
  if (!cfg.homed)      { uint8_t s[4] = {L_r, L_S, L_t, 0}; disp.setSegments(s); return; }
  float mm = posToMm(readPos());
  int v = cfg.inches ? (int)lroundf(mm / 25.4f) : (int)lroundf(mm / 10.0f);
  disp.showNumberDec(v, false);
}

// ======================= WiFi + σελίδα για το κινητό =======================
WebServer web(80);
bool staTried = false, apOn = false;
uint32_t wifiStartMs = 0;

const char PAGE[] PROGMEM = R"HTML(<!DOCTYPE html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>Desk</title>
<style>
body{font-family:system-ui,sans-serif;margin:0;padding:16px;background:#111;color:#eee;max-width:460px;margin:auto}
h1{font-size:64px;text-align:center;margin:8px 0 0}#st{text-align:center;color:#aaa;min-height:22px}
.row{display:grid;grid-template-columns:1fr 1fr;gap:12px;margin:14px 0}
button{font:inherit;font-size:18px;border:0;border-radius:14px;padding:16px;background:#2a2a2a;color:#eee;touch-action:none;user-select:none}
.big{font-size:44px;padding:26px;background:#ffcf00;color:#111;font-weight:800}
#stop{width:100%;background:#d22;color:#fff;font-weight:800;font-size:22px}
.mem{display:grid;grid-template-columns:2fr 1fr;gap:8px;margin:8px 0}.save{background:#333;font-size:15px}
details{margin-top:18px;background:#1c1c1c;border-radius:14px;padding:12px}summary{font-weight:700}
label{display:block;margin:10px 0 4px}input{font:inherit;width:100%;box-sizing:border-box;padding:10px;border-radius:10px;border:0}
</style></head><body>
<h1 id="h">--</h1><div id="st"></div>
<div class="row"><button class="big" id="up">▲</button><button class="big" id="dn">▼</button></div>
<button id="stop" onclick="c('stop')" data-el="ΣΤΟΠ">STOP</button>
<div id="mems"></div>
<details><summary data-el="Ρυθμίσεις">Settings</summary>
<button onclick="c('home')" style="width:100%;margin-top:10px" data-el="Reset: βρες τον πάτο">Reset: find the bottom</button>
<div class="row"><button id="lk" onclick="c('lock')"></button><button onclick="c('units')" data-el="cm / ίντσες">cm / inches</button></div>
<label><span data-el="Ευαισθησία σύγκρουσης (0 = κλειστή, 8 = πολύ ευαίσθητη)">Collision sensitivity (0 = off, 8 = very sensitive)</span>: <b id="sv"></b></label>
<input type="range" min="0" max="8" id="sens" onchange="c('sens&v='+this.value)">
<button onclick="if(confirm(T('Αντιστροφή φοράς; Μετά χρειάζεται reset.','Reverse the direction? It needs a reset afterwards.')))c('invert')" style="width:100%;margin-top:12px" data-el="Το γραφείο πάει ανάποδα">The desk moves the wrong way</button>
<label data-el="WiFi σπιτιού (όνομα)">Home WiFi (name)</label><input id="ws"><label data-el="Κωδικός">Password</label><input id="wp" type="password">
<button onclick="fetch('/api/wifi?s='+encodeURIComponent(ws.value)+'&p='+encodeURIComponent(wp.value)).then(()=>alert(T('Αποθηκεύτηκε. Το γραφείο ξεκινάει ξανά.','Saved. The desk is restarting.')))" style="width:100%;margin-top:10px" data-el="Αποθήκευση WiFi">Save WiFi</button>
<p id="ip" style="color:#888"></p></details>
<script>
const $=id=>document.getElementById(id);
// Η σελίδα είναι στα αγγλικά. Γίνεται ελληνική αν τα ελληνικά είναι στις γλώσσες του κινητού
const el=(navigator.languages||[navigator.language]).some(l=>/^el/i.test(l)),T=(a,b)=>el?a:b;
if(el){document.documentElement.lang='el';document.title='Γραφείο';document.querySelectorAll('[data-el]').forEach(e=>e.textContent=e.dataset.el)}
function c(x){return fetch('/api/c?c='+x).then(r=>r.json()).then(show).catch(()=>{})}
let hold=null;
function press(d){c('hold&d='+d);clearInterval(hold);hold=setInterval(()=>c('hold&d='+d),150)}
function rel(){if(hold){clearInterval(hold);hold=null;c('stop')}}
for(const[id,d]of[['up',1],['dn',-1]]){const b=$(id);b.onpointerdown=e=>{e.preventDefault();press(d)};b.onpointerup=b.onpointercancel=b.onpointerleave=rel}
document.addEventListener('visibilitychange',rel);
function show(s){
 $('h').textContent=s.homed?s.h+(s.inch?'″':''):'rSt';
 $('st').textContent=s.err?T('Σφάλμα E','Error E')+String(s.err).padStart(2,'0')+(s.err==5?T(': σύγκρουση',': collision'):T(': το μοτέρ δεν γύρισε',": the motor didn't turn")):s.hot?T('Ξεκούραση μοτέρ (HOt)','Motor cooling down (HOt)'):s.locked?T('Κλειδωμένο','Locked'):!s.homed?T('Πάτα Reset στις ρυθμίσεις ή ▼ στο γραφείο','Press Reset in the settings or ▼ on the desk'):s.moving?T('Κινείται…','Moving…'):'';
 $('lk').textContent=s.locked?T('Ξεκλείδωμα','Unlock'):T('Κλείδωμα','Lock');$('sv').textContent=s.sens;if(document.activeElement!==$('sens'))$('sens').value=s.sens;
 $('ip').textContent=T('Διεύθυνση: ','Address: ')+s.ip;
 let m='';s.mem.forEach((v,i)=>{m+=`<div class="mem"><button onclick="c('go&i=${i}')">${T('Μνήμη','Preset')} ${i+1}${v>0?' · '+v:''}</button><button class="save" onclick="if(confirm(T('Αποθήκευση του τωρινού ύψους στη μνήμη ${i+1};','Save the current height to preset ${i+1}?')))c('save&i=${i}')">${T('Αποθήκευση','Save')}</button></div>`});
 if($('mems').dataset.v!==m){$('mems').innerHTML=m;$('mems').dataset.v=m}
}
setInterval(()=>{if(!hold)c('ping')},700);c('ping');
</script></body></html>)HTML";

String fmtH(int32_t mm) {
  if (mm <= 0) return "";
  return cfg.inches ? String((int)lroundf(mm / 25.4f)) : String((int)lroundf(mm / 10.0f));
}
void sendStatus() {
  String ip = WiFi.status() == WL_CONNECTED ? WiFi.localIP().toString() : WiFi.softAPIP().toString();
  String j = "{\"h\":\"" + fmtH((int32_t)posToMm(readPos())) + "\",\"homed\":" + (cfg.homed ? "true" : "false") +
    ",\"inch\":" + (cfg.inches ? "true" : "false") + ",\"err\":" + String((int)err) +
    ",\"hot\":" + (hot ? "true" : "false") + ",\"locked\":" + (cfg.locked ? "true" : "false") +
    ",\"moving\":" + (mv.mode != IDLE ? "true" : "false") + ",\"sens\":" + String(cfg.sens) +
    ",\"mm\":" + String((int)lroundf(posToMm(readPos()))) + ",\"lo\":" + String((int)cfg.limLowMm) + ",\"hi\":" + String((int)cfg.limHighMm) +
    ",\"ip\":\"" + ip + "\",\"mem\":[";
  for (int i = 0; i < 4; i++) j += "\"" + fmtH(cfg.memMm[i]) + "\"" + (i < 3 ? "," : "");
  j += "]}";
  web.sendHeader("Cache-Control", "no-store");
  web.send(200, "application/json", j);
}
void handleCmd() {
  String c = web.arg("c");
  uint32_t now = millis();
  if (c == "stop") { requestStop(); pressDir = 0; }
  else if (c == "hold") {
    int d = web.arg("d").toInt() > 0 ? +1 : -1;
    // Κάθε πάτημα ξεκινάει ΜΙΑ κίνηση. Μετά από σύγκρουση ή όριο πρέπει να αφήσεις και να ξαναπατήσεις,
    // αλλιώς όσο κρατάς θα ξαναπήγαινε πάνω στο εμπόδιο.
    if (d != pressDir || now - pressMs > WEB_HOLD_MS) { pressDir = d; pressUsed = false; err = ERR_NONE; }
    pressMs = now;
    if (!pressUsed && mv.mode == IDLE && !cfg.locked && cfg.homed) {
      startMove(d, MANUAL);
      if (mv.mode == MANUAL) { mv.fromWeb = true; pressUsed = true; }
    }
    if (mv.mode == MANUAL && mv.fromWeb && mv.dir == d) webHoldMs = now;
  }
  else if (c == "go" && !cfg.locked && mv.mode == IDLE) {
    int i = web.arg("i").toInt();
    if (i >= 0 && i < 4 && cfg.memMm[i] > 0) { err = ERR_NONE; goToMm(cfg.memMm[i]); }
  }
  else if (c == "goto" && !cfg.locked && cfg.homed && mv.mode == IDLE) {   // πήγαινε σε συγκεκριμένο ύψος
    int mm = web.arg("mm").toInt();
    if (mm >= cfg.limLowMm && mm <= cfg.limHighMm) { err = ERR_NONE; goToMm(mm); }
  }
  else if (c == "save" && cfg.homed) {
    int i = web.arg("i").toInt();
    if (i >= 0 && i < 4) { cfg.memMm[i] = (int32_t)posToMm(readPos()); saveConfig(); beep(200); showMsg(L_S, L_DASH, disp.encodeDigit(i + 1), 0, 1200); }
  }
  else if (c == "home" && mv.mode == IDLE && !cfg.locked) { err = ERR_NONE; cfg.homed = false; startMove(-1, HOMING); }
  else if (c == "lock") { cfg.locked = !cfg.locked; saveConfig(); if (cfg.locked) showMsg(L_L, L_O, L_C, 0, 1500); }
  else if (c == "units") { cfg.inches = !cfg.inches; saveConfig(); }
  else if (c == "sens") { cfg.sens = constrain((int)web.arg("v").toInt(), 0, 8); saveConfig(); }
  else if (c == "invert" && mv.mode == IDLE) {
    cfg.motorInvert = !cfg.motorInvert; cfg.hallInvert = !cfg.hallInvert; cfg.homed = false; saveConfig();
    showMsg(L_i, L_n, L_u, 0, 1500);
  }
  sendStatus();
}
void handleWifiSave() {
  String s = web.arg("s"), p = web.arg("p");
  if (s.length() == 0 || s.length() > 32 || p.length() > 64) { web.send(400, "text/plain", "bad"); return; }
  strncpy(cfg.ssid, s.c_str(), sizeof(cfg.ssid) - 1); cfg.ssid[sizeof(cfg.ssid) - 1] = 0;
  strncpy(cfg.pass, p.c_str(), sizeof(cfg.pass) - 1); cfg.pass[sizeof(cfg.pass) - 1] = 0;
  saveConfig();
  web.send(200, "text/plain", "ok");
  delay(300);
  hardStop();
  ESP.restart();
}
void startAp() {
  if (apOn) return;
  WiFi.mode(cfg.ssid[0] ? WIFI_AP_STA : WIFI_AP);
  WiFi.softAP(AP_SSID, AP_PASS);
  apOn = true;
  Serial.printf(TR("WiFi \"%s\" (κωδικός %s): άνοιξε http://%s\n", "WiFi \"%s\" (password %s): open http://%s\n"), AP_SSID, AP_PASS, WiFi.softAPIP().toString().c_str());
}
volatile uint8_t wifiFail = 0;   // γιατί απέτυχε τελευταία φορά η σύνδεση στο WiFi (0 = δεν απέτυχε)
void wifiScan() {
  if (mv.mode != IDLE) { Serial.println(TR("Πρώτα σταμάτα την κίνηση.", "Stop the movement first.")); return; }   // η αναζήτηση κρατάει λίγα δευτ.
  bool retry = cfg.ssid[0] && WiFi.status() != WL_CONNECTED;
  if (retry) { WiFi.disconnect(); delay(200); }   // όσο προσπαθεί να συνδεθεί δεν γίνεται αναζήτηση
  int n = WiFi.scanNetworks();
  Serial.printf(TR("Δίκτυα που πιάνω: %d\n", "Networks in range: %d\n"), n < 0 ? 0 : n);
  bool seen = false;
  for (int i = 0; i < n; i++) {
    bool mine = WiFi.SSID(i) == cfg.ssid;
    seen |= mine;
    Serial.printf(TR("  %-32s %d dBm, κανάλι %d%s\n", "  %-32s %d dBm, channel %d%s\n"), WiFi.SSID(i).c_str(), (int)WiFi.RSSI(i), (int)WiFi.channel(i), mine ? TR("  <- αυτό ζητάω", "  <- looking for this one") : "");
  }
  WiFi.scanDelete();
  if (cfg.ssid[0] && !seen) Serial.printf(TR("Το \"%s\" ΔΕΝ είναι στη λίστα.\n", "\"%s\" is NOT in the list.\n"), cfg.ssid);
  if (wifiFail) Serial.printf(TR("Τελευταία αποτυχία: %s (%d)\n", "Last failure: %s (%d)\n"), WiFi.disconnectReasonName((wifi_err_reason_t)wifiFail), wifiFail);
  if (retry) WiFi.begin(cfg.ssid, cfg.pass);
}
void setupWifi() {
  WiFi.onEvent([](WiFiEvent_t, WiFiEventInfo_t info) {
    uint8_t r = info.wifi_sta_disconnected.reason;
    if (r != WIFI_REASON_ASSOC_LEAVE) wifiFail = r;   // όχι όταν αποσυνδεόμαστε εμείς
  }, ARDUINO_EVENT_WIFI_STA_DISCONNECTED);
  if (!cfg.ssid[0] && HOME_WIFI_NAME[0]) {   // από τον κώδικα, αν δεν έχει αποθηκευτεί άλλο
    strncpy(cfg.ssid, HOME_WIFI_NAME, sizeof(cfg.ssid) - 1);
    strncpy(cfg.pass, HOME_WIFI_PASSWORD, sizeof(cfg.pass) - 1);
  }
  if (cfg.ssid[0]) {
    WiFi.mode(WIFI_STA);
    WiFi.begin(cfg.ssid, cfg.pass);
    staTried = true; wifiStartMs = millis();
    Serial.printf(TR("Σύνδεση στο WiFi \"%s\"...\n", "Joining WiFi \"%s\"...\n"), cfg.ssid);
  } else startAp();
  web.on("/", []() { web.send_P(200, "text/html; charset=utf-8", PAGE); });
  web.on("/api/c", handleCmd);
  web.on("/api/wifi", handleWifiSave);
  web.begin();
}
void updateWifi(uint32_t now) {
  web.handleClient();
  static bool announced = false;
  if (staTried && !announced && WiFi.status() == WL_CONNECTED) {
    announced = true;
    MDNS.begin(MDNS_NAME);
    Serial.printf(TR("WiFi OK: άνοιξε http://%s ή http://%s.local\n", "WiFi OK: open http://%s or http://%s.local\n"), WiFi.localIP().toString().c_str(), MDNS_NAME);
    // Το τελευταίο νούμερο της διεύθυνσης στην οθόνη για 10 δευτ., π.χ. "-37"
    int o = WiFi.localIP()[3];
    showMsg(L_DASH, o >= 100 ? disp.encodeDigit(o / 100) : 0, o >= 10 ? disp.encodeDigit(o / 10 % 10) : 0, disp.encodeDigit(o % 10), 10000);
  }
  if (staTried && !announced && !apOn && now - wifiStartMs > WIFI_TRY_MS) {
    Serial.println(TR("Δεν συνδέθηκε στο WiFi του σπιτιού. Ανοίγω το δικό μου.", "Could not join the home WiFi. Opening my own."));
    startAp();
  }
}

// ======================= Serial =======================
int32_t calStart = 0;
void printStatus() {
  Serial.printf(TR("Ύψος %.1f mm | pos %d | ppm %.3f | reset %d | όρια %d-%d | μνήμες %d %d %d %d\n", "Height %.1f mm | pos %d | ppm %.3f | reset %d | limits %d-%d | presets %d %d %d %d\n"),
    posToMm(readPos()), readPos(), cfg.pulsesPerMm, cfg.homed, cfg.limLowMm, cfg.limHighMm,
    cfg.memMm[0], cfg.memMm[1], cfg.memMm[2], cfg.memMm[3]);
  Serial.printf("invert %d | hallInv %d | sens %d | run %.0f s | hot %d | err E%02d | wifi %s\n",
    cfg.motorInvert, cfg.hallInvert, cfg.sens, runAccumMs / 1000, hot, (int)err,
    WiFi.status() == WL_CONNECTED ? WiFi.localIP().toString().c_str() : (apOn ? "Grafeio 192.168.4.1" : "-"));
}
void handleSerial() {
  static String line;
  while (Serial.available()) {
    char c = Serial.read();
    if (c != '\n' && c != '\r') { line += c; continue; }
    line.trim();
    if (line.isEmpty()) continue;
    String cmd = line; line = "";
    Serial.println(String("> ") + cmd);
    if (cmd == "help") {
      Serial.println("status | home | jog up | jog down | stop | invert | sens <0-8> | inches | cm | lock | unlock");
      Serial.println("cal start | cal <mm> | height <mm> | min <mm> | max <mm> | limits reset | wifi scan | wifi reset | factory");
    }
    else if (cmd == "status") printStatus();
    else if (cmd == "stop") requestStop();
    else if (cmd == "home") { err = ERR_NONE; cfg.homed = false; startMove(-1, HOMING); }
    else if (cmd == "jog up")   startMove(+1, TARGET, readPos() + (int32_t)(30 * cfg.pulsesPerMm));
    else if (cmd == "jog down") startMove(-1, TARGET, readPos() - (int32_t)(30 * cfg.pulsesPerMm));
    else if (cmd == "invert") {
      cfg.motorInvert = !cfg.motorInvert; cfg.hallInvert = !cfg.hallInvert; cfg.homed = false; saveConfig();
      Serial.println(TR("Αντιστροφή φοράς. Κάνε ξανά reset (home).", "Direction reversed. Reset again (home)."));
    }
    else if (cmd.startsWith("sens ")) { cfg.sens = constrain((int)cmd.substring(5).toInt(), 0, 8); saveConfig(); }
    else if (cmd == "inches") { cfg.inches = true; saveConfig(); }
    else if (cmd == "cm")     { cfg.inches = false; saveConfig(); }
    else if (cmd == "lock")   { cfg.locked = true; saveConfig(); }
    else if (cmd == "unlock") { cfg.locked = false; saveConfig(); }
    else if (cmd == "cal start") { calStart = readPos(); Serial.println(TR("Κίνησε το γραφείο και μέτρα πόσα mm.", "Move the desk and measure how many mm it moved.")); }
    else if (cmd.startsWith("cal ")) {
      float mm = cmd.substring(4).toFloat();
      int32_t d = abs(readPos() - calStart);
      if (mm > 10 && d > 10) {
        float h = posToMm(readPos());
        cfg.pulsesPerMm = d / mm; writePos(mmToPos(h)); saveConfig();
        Serial.printf("pulsesPerMm = %.3f\n", cfg.pulsesPerMm);
      } else Serial.println(TR("Πολύ μικρή κίνηση.", "The movement is too small."));
    }
    else if (cmd.startsWith("height ")) { writePos(mmToPos(cmd.substring(7).toFloat())); cfg.homed = true; saveConfig(); }
    else if (cmd.startsWith("min ")) { cfg.minMm = cmd.substring(4).toInt(); saveConfig(); }
    else if (cmd.startsWith("max ")) { cfg.maxMm = cmd.substring(4).toInt(); saveConfig(); }
    else if (cmd == "limits reset") { cfg.limLowMm = cfg.minMm; cfg.limHighMm = cfg.maxMm; saveConfig(); }
    else if (cmd == "wifi scan") wifiScan();
    else if (cmd == "wifi reset") { cfg.ssid[0] = 0; cfg.pass[0] = 0; saveConfig(); hardStop(); ESP.restart(); }
    else if (cmd == "factory") { cfg = Config(); saveConfig(); Serial.println(TR("Επαναφορά ρυθμίσεων.", "Settings restored.")); }
    else Serial.println(TR("Άγνωστη εντολή, γράψε help", "Unknown command, type help"));
  }
}

void setup() {
  // Πρώτα το μοτέρ σε στοπ, πριν από οτιδήποτε άλλο
  pinMode(PIN_DIR, OUTPUT); digitalWrite(PIN_DIR, LOW);
  ledcAttach(PIN_PWM, PWM_FREQ, PWM_BITS);
  ledcWrite(PIN_PWM, 0);

  Serial.begin(115200);
  prefs.begin("desk", false);
  loadConfig();
  if (cfg.inMotion) { cfg.homed = false; cfg.inMotion = false; saveConfig(); }

  for (Btn* b : btns) pinMode(b->pin, INPUT_PULLUP);
  pinMode(PIN_BUZZ, OUTPUT); digitalWrite(PIN_BUZZ, LOW);

  pinMode(PIN_H1, INPUT); pinMode(PIN_H2, INPUT);   // pull-up εξωτερικά (βλ. οδηγό)
  { uint32_t in = REG_READ(GPIO_IN_REG); gQ = ((in >> 19) & 1) | (((in >> 18) & 1) << 1); }
  writePos(cfg.savedPos);
  attachInterrupt(digitalPinToInterrupt(PIN_H1), hallIsr, CHANGE);
  attachInterrupt(digitalPinToInterrupt(PIN_H2), hallIsr, CHANGE);

  disp.setBrightness(4);
  lastLoopMs = millis();
  setupWifi();
  Serial.println(TR("Desk controller v3 έτοιμος. Γράψε help.", "Desk controller v3 ready. Type help."));
  printStatus();
}

void loop() {
  uint32_t now = millis();
  readButtons(now);
  handleButtons(now);
  updateMotion(now);
  updateDuty(now);
  updateDisplay(now);
  updateWifi(now);
  handleSerial();
  if (beepUntil && now >= beepUntil) { digitalWrite(PIN_BUZZ, LOW); beepUntil = 0; }
}
