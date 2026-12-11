// ============================================================================
//  ApexMultiAssetBot.mq5 — multi-asset, multi-symbol MetaTrader 5 Expert
//
//  MT5 port of the ApexMultiAssetBot cTrader cBot. Same engine, same
//  defaults: one instance trades a portfolio of symbols (FX, metals,
//  indices, crypto, commodities) from a single chart.
//
//   ENTRIES : Donchian N-bar breakout, MACD+EMA+HTF-bias momentum with
//             tick-volume spike and body-quality candle, or Confluence
//             (breakout confirmed by momentum).
//   FILTERS : ATR regime percentile, expansion bar, max chase distance,
//             ATR-% spread cap, session windows, day switches, rollover
//             blackout, Friday close-out. Crypto ignores sessions by default.
//   RISK    : risk-% sizing from SL distance, portfolio heat cap, correlation
//             bucket caps (Metals/FX/Indices/Crypto/Commodities), basket
//             daily loss limit with optional flatten, consecutive-loss halt,
//             equity trailing drawdown stop, basket profit lock, max
//             positions total / per symbol.
//   EXITS   : ATR chandelier trailing (never widened), OBMax-style fixed-gap
//             tighten at +2R floored at breakeven, BE move at 1R, partial at
//             1R, opposite M-bar channel exit, max trade duration.
//   STATE   : equity peak and per-position best-move are persisted in
//             terminal Global Variables, so a restart keeps the drawdown
//             anchor and the +2R trailing state.
//
//  Attach to ONE chart (any timeframe, 15m recommended). Symbol names must
//  match your broker. Backtest with "Every tick based on real ticks".
// ============================================================================

#property copyright "jeromefaulle-bot"
#property version   "1.00"

#include <Trade\Trade.mqh>

CTrade trade;

// ------------------------- Inputs -------------------------

input group "General"
input string InpSymbols = "XAUUSD,EURUSD,GBPUSD,USDJPY,BTCUSD,NAS100"; // Symbols (comma separated)
input long   InpMagic = 329655;                // Magic number
input ENUM_TIMEFRAMES InpTimeframe = PERIOD_M15; // Entry timeframe
input ENUM_TIMEFRAMES InpHtf = PERIOD_H1;        // HTF bias timeframe

enum ENUM_APEX_STRATEGY
{
    STRATEGY_DONCHIAN = 0,     // Donchian
    STRATEGY_MOMENTUM = 1,     // Momentum
    STRATEGY_CONFLUENCE = 2,   // Confluence
    STRATEGY_ORDERBLOCK = 3    // Order Block (SMC)
};

input group "Strategy"
input ENUM_APEX_STRATEGY InpStrategy = STRATEGY_CONFLUENCE; // Strategy mode

input group "Donchian Engine"
input int  InpEntryLookback = 40;      // Breakout lookback N
input int  InpExitLookback = 10;       // Opposite exit lookback M
input bool InpUseTrendFilter = true;   // Use EMA trend filter
input int  InpTrendEmaPeriod = 200;    // Trend EMA period
input bool InpBothDirections = true;   // Allow both directions

input group "Momentum Engine"
input int    InpEmaFast = 20;          // EMA fast
input int    InpEmaSlow = 50;          // EMA slow
input int    InpMacdFast = 9;          // MACD fast
input int    InpMacdSlow = 21;         // MACD slow
input int    InpMacdSignal = 6;        // MACD signal
input double InpVolumeSpike = 1.8;     // Volume spike factor
input int    InpVolumeSmaPeriod = 20;  // Volume SMA period
input double InpMinBodyPercent = 55.0; // Min body % of range
input bool   InpUseHtfBias = true;     // Use HTF bias filter
input int    InpHtfEmaPeriod = 50;     // HTF EMA period

input group "Quality Filters"
input double InpAtrRegimePct = 25.0;   // ATR regime min percentile %, 0 = off
input double InpExpansionAtrPct = 80.0;// Expansion bar min (% ATR), 0 = off
input double InpMaxChaseAtr = 1.0;     // Max entry distance (x ATR), 0 = off
input int    InpCooldownBars = 3;      // Cooldown bars after exit (per symbol)

input group "Order Block (SMC) Engine"
input int    InpObMinScore = 3;        // Min OB quality score (0-4)
input double InpObImpulseAtrMult = 1.5;// Impulse min (x ATR)
input double InpObImpulseBodyPct = 60.0;// Impulse min body % of range
input int    InpObMaxZoneAgeBars = 60; // Max zone age (bars), 0 = off
input int    InpObSwingLookback = 12;  // CHoCH swing lookback (bars)
input double InpObSlBufferAtrMult = 0.5; // SL buffer beyond zone (x ATR)
input ENUM_TIMEFRAMES InpObTriggerTf = PERIOD_M1; // OB trigger timeframe (CHoCH entry TF)

input group "Risk"
input double InpRiskPercent = 0.5;     // Risk % per trade
input double InpSlAtrMult = 3.0;       // SL ATR multiplier
input int    InpAtrPeriod = 20;        // ATR period
input double InpMaxHeatPercent = 4.0;  // Portfolio heat cap %, 0 = off
input double InpMaxBucketHeatPercent = 3.0; // Bucket heat cap %, 0 = off
input double InpDailyLossPercent = 2.0;// Daily loss limit %
input bool   InpCloseAllOnDailyLoss = true; // Flatten all on daily loss
input int    InpMaxConsecLosses = 6;   // Max consecutive losses (basket)
input double InpMaxSpreadAtrPct = 25.0;// Max spread (% of ATR)
input int    InpMaxPositionsTotal = 6; // Max positions total
input int    InpMaxPositionsPerSymbol = 1; // Max positions per symbol

input group "Exits"
input double InpChandelierAtrMult = 3.0;  // Chandelier ATR multiplier
input double InpTrailStepAtrPct = 10.0;   // Trail step min (% of ATR)
input bool   InpUseChannelExit = true;    // Use channel exit (M bars)
input bool   InpTightenAt2R = true;       // Tighten trail at 2R (fixed gap)
input double InpTightTrailGapPips = 7.0;  // Tight trail gap (pips)
input double InpBreakevenTriggerR = 1.0;  // Breakeven trigger (R), 0 = off
input double InpPartialClosePercent = 0;  // Partial close % at 1R
input int    InpMaxDurationBars = 0;      // Max trade duration (bars, 0 = off)

input group "Sessions (UTC)"
input bool   InpTradeLondon = true;
input string InpLondonStart = "07:00";
input string InpLondonEnd = "16:00";
input bool   InpTradeNewYork = true;
input string InpNewYorkStart = "12:00";
input string InpNewYorkEnd = "21:00";
input bool   InpTradeAsia = false;
input string InpAsiaStart = "23:00";
input string InpAsiaEnd = "08:00";
input bool   InpCryptoIgnoresSessions = true;
input bool   InpTradeMonday = true;
input bool   InpTradeTuesday = true;
input bool   InpTradeWednesday = true;
input bool   InpTradeThursday = true;
input bool   InpTradeFriday = true;
input string InpFridayClose = "20:30";     // Friday close all (UTC), blank = off
input string InpRolloverStart = "21:55";   // Rollover blackout start (UTC)
input string InpRolloverEnd = "22:15";     // Rollover blackout end (UTC)

input group "Basket Safety"
input double InpBasketProfitLockPct = 2.0; // Basket profit lock %, 0 = off
input double InpEquityTrailStopPct = 6.0;  // Equity trailing stop %, 0 = off

// ------------------------- State -------------------------

struct ApexSymbolCtx
{
    string   name;
    string   bucket;
    int      atrHandle;
    int      trendEmaHandle;
    int      emaFastHandle;
    int      emaSlowHandle;
    int      macdHandle;
    int      htfEmaHandle;
    datetime lastClosedBarTime;
    datetime cooldownUntil;
    datetime lastTrigBarTime;
};

ApexSymbolCtx g_ctx[];
int      g_symbolCount = 0;

datetime g_currentDay = 0;
double   g_dayStartEquity = 0.0;
double   g_peakEquity = 0.0;
bool     g_peakLoaded = false;
datetime g_lastGuardLog = 0;

const string PEAK_GV_PREFIX = "APEX_PEAK_";
const string BEST_GV_PREFIX = "APEX_BEST_";


// ------------------------- Order Block (SMC) state -------------------------

#define MAX_OB_ZONES 8
bool     g_obActive[MAX_OB_ZONES];
bool     g_obBull[MAX_OB_ZONES];
int      g_obCtx[MAX_OB_ZONES];
double   g_obTop[MAX_OB_ZONES];
double   g_obBottom[MAX_OB_ZONES];
datetime g_obCreated[MAX_OB_ZONES];
bool     g_obRetested[MAX_OB_ZONES];

void ObResetAll()
{
    for (int i = 0; i < MAX_OB_ZONES; i++)
        g_obActive[i] = false;
}

int ObFindFreeSlot()
{
    for (int i = 0; i < MAX_OB_ZONES; i++)
    {
        if (!g_obActive[i]) return i;
        if (InpObMaxZoneAgeBars > 0
            && (TimeCurrent() - g_obCreated[i]) > (ulong)((long)InpObMaxZoneAgeBars * PeriodSeconds(InpTimeframe)))
        {
            g_obActive[i] = false;
            return i;
        }
    }
    return -1;
}

// ------------------------- Utility helpers -------------------------

int CtxIndex(const string symbol)
{
    for (int i = 0; i < g_symbolCount; i++)
        if (g_ctx[i].name == symbol)
            return i;
    return -1;
}

int CountBotPositions(const string symbol = NULL)
{
    int count = 0;
    for (int i = PositionsTotal() - 1; i >= 0; i--)
    {
        ulong ticket = PositionGetTicket(i);
        if (ticket == 0) continue;
        if (PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
        if (symbol != NULL && PositionGetString(POSITION_SYMBOL) != symbol) continue;
        count++;
    }
    return count;
}

bool SelectBotPosition(const int index, ulong &ticket, string &symbol, long &type,
                       double &entry, double &sl, double &tp, double &volume, double &profit,
                       datetime &entryTime)
{
    ticket = PositionGetTicket(index);
    if (ticket == 0) return false;
    if (PositionGetInteger(POSITION_MAGIC) != InpMagic) return false;
    symbol = PositionGetString(POSITION_SYMBOL);
    type = PositionGetInteger(POSITION_TYPE);
    entry = PositionGetDouble(POSITION_PRICE_OPEN);
    sl = PositionGetDouble(POSITION_SL);
    tp = PositionGetDouble(POSITION_TP);
    volume = PositionGetDouble(POSITION_VOLUME);
    profit = PositionGetDouble(POSITION_PROFIT) + PositionGetDouble(POSITION_SWAP);
    entryTime = (datetime)PositionGetInteger(POSITION_TIME);
    return true;
}

string ClassifyBucket(const string symbolName)
{
    string s = symbolName;
    StringToUpper(s);
    if (StringFind(s, "XAU") >= 0 || StringFind(s, "XAG") >= 0 || StringFind(s, "GOLD") >= 0
        || StringFind(s, "SILVER") >= 0 || StringFind(s, "PLAT") >= 0 || StringFind(s, "PALL") >= 0)
        return "Metals";
    if (StringFind(s, "BTC") >= 0 || StringFind(s, "ETH") >= 0 || StringFind(s, "XRP") >= 0
        || StringFind(s, "SOL") >= 0 || StringFind(s, "ADA") >= 0 || StringFind(s, "DOGE") >= 0
        || StringFind(s, "LTC") >= 0 || StringFind(s, "CRYPTO") >= 0 || StringFind(s, "BCH") >= 0
        || StringFind(s, "DOT") >= 0 || StringFind(s, "AVAX") >= 0 || StringFind(s, "LINK") >= 0)
        return "Crypto";
    if (StringFind(s, "NAS") >= 0 || StringFind(s, "NDX") >= 0 || StringFind(s, "US30") >= 0
        || StringFind(s, "US500") >= 0 || StringFind(s, "USTEC") >= 0 || StringFind(s, "SPX") >= 0
        || StringFind(s, "DJI") >= 0 || StringFind(s, "DAX") >= 0 || StringFind(s, "GER") >= 0
        || StringFind(s, "DE40") >= 0 || StringFind(s, "UK100") >= 0 || StringFind(s, "FTSE") >= 0
        || StringFind(s, "CAC") >= 0 || StringFind(s, "JPN") >= 0 || StringFind(s, "NIKKEI") >= 0
        || StringFind(s, "HK50") >= 0 || StringFind(s, "AUS200") >= 0 || StringFind(s, "EU50") >= 0
        || StringFind(s, "ESP35") >= 0)
        return "Indices";
    if (StringFind(s, "OIL") >= 0 || StringFind(s, "WTI") >= 0 || StringFind(s, "BRENT") >= 0
        || StringFind(s, "XBR") >= 0 || StringFind(s, "XTB") >= 0 || StringFind(s, "NATGAS") >= 0
        || StringFind(s, "NGAS") >= 0 || StringFind(s, "COPPER") >= 0 || StringFind(s, "COCOA") >= 0
        || StringFind(s, "COFFEE") >= 0)
        return "Commodities";
    return "FX";
}

int ParseTimeToSeconds(const string text)
{
    string parts[];
    if (StringSplit(text, ':', parts) < 1) return 0;
    int h = (int)StringToInteger(parts[0]);
    int m = 0;
    if (ArraySize(parts) > 1) m = (int)StringToInteger(parts[1]);
    return h * 3600 + m * 60;
}

bool InWindowMql(const datetime t, const string start, const string end)
{
    int s = ParseTimeToSeconds(start);
    int e = ParseTimeToSeconds(end);
    MqlDateTime dt;
    TimeToStruct(t, dt);
    int cur = dt.hour * 3600 + dt.min * 60;
    if (s <= e) return (cur >= s && cur < e);
    return (cur >= s || cur < e);
}

bool InSession(const datetime t)
{
    if (InpTradeLondon && InWindowMql(t, InpLondonStart, InpLondonEnd)) return true;
    if (InpTradeNewYork && InWindowMql(t, InpNewYorkStart, InpNewYorkEnd)) return true;
    if (InpTradeAsia && InWindowMql(t, InpAsiaStart, InpAsiaEnd)) return true;
    return false;
}

bool DayEnabled(const datetime t)
{
    MqlDateTime dt;
    TimeToStruct(t, dt);
    switch (dt.day_of_week)
    {
        case 1: return InpTradeMonday;
        case 2: return InpTradeTuesday;
        case 3: return InpTradeWednesday;
        case 4: return InpTradeThursday;
        case 5: return InpTradeFriday;
        default: return false;
    }
}

bool IsRolloverBlackout(const datetime t)
{
    if (StringLen(InpRolloverStart) == 0 || StringLen(InpRolloverEnd) == 0) return false;
    return InWindowMql(t, InpRolloverStart, InpRolloverEnd);
}

// ------------------------- Indicator reads -------------------------

double ReadBuffer1(const int handle, const int buffer, const int shift)
{
    double buf[1];
    if (CopyBuffer(handle, buffer, shift, 1, buf) != 1) return 0.0;
    return buf[0];
}

double AtrAt(const ApexSymbolCtx &ctx)
{
    double v = ReadBuffer1(ctx.atrHandle, 0, 1);
    return (v > 0) ? v : 0.0;
}

// ------------------------- Sessions / daily state -------------------------

void UpdateDailyWindow()
{
    datetime today = TimeCurrent() - (TimeCurrent() % 86400);
    if (today == g_currentDay) return;
    g_currentDay = today;
    g_dayStartEquity = AccountInfoDouble(ACCOUNT_BALANCE);
    GlobalVariableSet(PEAK_GV_PREFIX + IntegerToString(InpMagic), g_peakEquity);
}

void TrackEquityPeak()
{
    double equity = AccountInfoDouble(ACCOUNT_EQUITY);
    if (equity > g_peakEquity)
    {
        g_peakEquity = equity;
        if (TimeCurrent() - g_lastGuardLog > 300)
        {
            GlobalVariableSet(PEAK_GV_PREFIX + IntegerToString(InpMagic), g_peakEquity);
            g_lastGuardLog = TimeCurrent();
        }
    }
}

bool EquityStopBreached()
{
    if (InpEquityTrailStopPct <= 0 || g_peakEquity <= 0) return false;
    return AccountInfoDouble(ACCOUNT_EQUITY) <= g_peakEquity * (1.0 - InpEquityTrailStopPct / 100.0);
}

double RealizedToday()
{
    double realized = 0.0;
    if (!HistorySelect(g_currentDay, TimeCurrent() + 60)) return 0.0;
    int deals = HistoryDealsTotal();
    for (int i = 0; i < deals; i++)
    {
        ulong deal = HistoryDealGetTicket(i);
        if (deal == 0) continue;
        if (HistoryDealGetInteger(deal, DEAL_MAGIC) != InpMagic) continue;
        if (HistoryDealGetInteger(deal, DEAL_ENTRY) != DEAL_ENTRY_OUT) continue;
        realized += HistoryDealGetDouble(deal, DEAL_PROFIT)
                  + HistoryDealGetDouble(deal, DEAL_SWAP)
                  + HistoryDealGetDouble(deal, DEAL_COMMISSION);
    }
    return realized;
}

double FloatingBasketPnl()
{
    double floating = 0.0;
    for (int i = PositionsTotal() - 1; i >= 0; i--)
    {
        ulong ticket; string symbol; long type; double entry, sl, tp, volume, profit; datetime entryTime;
        if (!SelectBotPosition(i, ticket, symbol, type, entry, sl, tp, volume, profit, entryTime)) continue;
        floating += profit;
    }
    return floating;
}

bool DailyLossExceeded()
{
    if (InpDailyLossPercent <= 0 || g_dayStartEquity <= 0) return false;
    double limit = g_dayStartEquity * InpDailyLossPercent / 100.0;
    return (RealizedToday() + FloatingBasketPnl()) <= -limit;
}

int ConsecutiveLossesToday()
{
    int count = 0;
    if (!HistorySelect(g_currentDay, TimeCurrent() + 60)) return 0;
    for (int i = HistoryDealsTotal() - 1; i >= 0; i--)
    {
        ulong deal = HistoryDealGetTicket(i);
        if (deal == 0) continue;
        if (HistoryDealGetInteger(deal, DEAL_MAGIC) != InpMagic) continue;
        if (HistoryDealGetInteger(deal, DEAL_ENTRY) != DEAL_ENTRY_OUT) continue;
        double net = HistoryDealGetDouble(deal, DEAL_PROFIT)
                   + HistoryDealGetDouble(deal, DEAL_SWAP)
                   + HistoryDealGetDouble(deal, DEAL_COMMISSION);
        if (net < 0) count++;
        else break;
    }
    return count;
}

// ------------------------- Portfolio heat -------------------------

double PositionRiskMoney(const string symbol, const double entry, const double sl, const double volume)
{
    double tickSize = SymbolInfoDouble(symbol, SYMBOL_TRADE_TICK_SIZE);
    double tickValue = SymbolInfoDouble(symbol, SYMBOL_TRADE_TICK_VALUE);
    if (tickSize <= 0 || tickValue <= 0) return 0.0;
    double dist = MathAbs(entry - sl);
    return dist / tickSize * tickValue * volume;
}

bool HeatAllows(const ApexSymbolCtx &ctx, const double newRiskPercent)
{
    if (InpMaxHeatPercent <= 0 && InpMaxBucketHeatPercent <= 0) return true;

    double equity = AccountInfoDouble(ACCOUNT_EQUITY);
    if (equity <= 0) return false;

    double totalHeat = 0.0;
    double bucketHeat = 0.0;
    for (int i = PositionsTotal() - 1; i >= 0; i--)
    {
        ulong ticket; string symbol; long type; double entry, sl, tp, volume, profit; datetime entryTime;
        if (!SelectBotPosition(i, ticket, symbol, type, entry, sl, tp, volume, profit, entryTime)) continue;
        if (sl <= 0) continue;
        double pct = PositionRiskMoney(symbol, entry, sl, volume) / equity * 100.0;
        totalHeat += pct;
        if (ClassifyBucket(symbol) == ctx.bucket) bucketHeat += pct;
    }

    if (InpMaxHeatPercent > 0 && totalHeat + newRiskPercent > InpMaxHeatPercent + 1e-9)
    {
        PrintFormat("[Skip][%s] heat %.2f%% + %.2f%% > cap %.2f%%", ctx.name, totalHeat, newRiskPercent, InpMaxHeatPercent);
        return false;
    }
    if (InpMaxBucketHeatPercent > 0 && bucketHeat + newRiskPercent > InpMaxBucketHeatPercent + 1e-9)
    {
        PrintFormat("[Skip][%s] %s bucket heat %.2f%% + %.2f%% > cap %.2f%%",
                    ctx.name, ctx.bucket, bucketHeat, newRiskPercent, InpMaxBucketHeatPercent);
        return false;
    }
    return true;
}

// ------------------------- Sizing -------------------------

double NormalizeLots(const string symbol, double lots)
{
    double step = SymbolInfoDouble(symbol, SYMBOL_VOLUME_STEP);
    double minLot = SymbolInfoDouble(symbol, SYMBOL_VOLUME_MIN);
    double maxLot = SymbolInfoDouble(symbol, SYMBOL_VOLUME_MAX);
    if (step <= 0) step = 0.01;
    lots = MathFloor(lots / step) * step;
    if (lots < minLot) lots = minLot;
    if (lots > maxLot) lots = maxLot;
    return lots;
}

double LotsForRisk(const string symbol, const double slDistance, const double riskPercent, const double equity)
{
    double tickSize = SymbolInfoDouble(symbol, SYMBOL_TRADE_TICK_SIZE);
    double tickValue = SymbolInfoDouble(symbol, SYMBOL_TRADE_TICK_VALUE);
    if (tickSize <= 0 || tickValue <= 0 || slDistance <= 0) return 0.0;
    double riskAmount = equity * riskPercent / 100.0;
    double lossPerLot = slDistance / tickSize * tickValue;
    if (lossPerLot <= 0) return 0.0;
    return NormalizeLots(symbol, riskAmount / lossPerLot);
}

double PipSizeOf(const string symbol)
{
    double point = SymbolInfoDouble(symbol, SYMBOL_POINT);
    int digits = (int)SymbolInfoInteger(symbol, SYMBOL_DIGITS);
    if (digits == 3 || digits == 5) return point * 10.0;
    return point;
}

// ------------------------- Entry gating -------------------------

bool EntriesAllowedNow(const ApexSymbolCtx &ctx, const datetime now)
{
    MqlDateTime dt;
    TimeToStruct(now, dt);
    long secOfDay = (long)(now % 86400);

    if (DayEnabled(now) == false) return false;
    if (dt.day_of_week == 5 && StringLen(InpFridayClose) > 0
        && secOfDay >= ParseTimeToSeconds(InpFridayClose)) return false;
    if (IsRolloverBlackout(now)) return false;

    bool sessionOk = (InpCryptoIgnoresSessions && ctx.bucket == "Crypto") || InSession(now);
    if (!sessionOk) return false;

    if (InpMaxConsecLosses > 0 && ConsecutiveLossesToday() >= InpMaxConsecLosses) return false;
    if (DailyLossExceeded()) return false;
    if (EquityStopBreached()) return false;
    return true;
}

// ------------------------- Signals -------------------------

int DonchianSignal(const ApexSymbolCtx &ctx, const double atr, const datetime closedBarTime)
{
    const string sym = ctx.name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    double highs[], lows[];
    ArraySetAsSeries(highs, true);
    ArraySetAsSeries(lows, true);
    if (CopyHigh(sym, tf, 2, InpEntryLookback, highs) != InpEntryLookback) return 0;
    if (CopyLow(sym, tf, 2, InpEntryLookback, lows) != InpEntryLookback) return 0;

    double highest = highs[ArrayMaximum(highs)];
    double lowest = lows[ArrayMinimum(lows)];
    double close = iClose(sym, tf, 1);

    if (close > highest)
    {
        if (!InpUseTrendFilter) return 1;
        double ema = ReadBuffer1(ctx.trendEmaHandle, 0, 1);
        return (close > ema) ? 1 : 0;
    }
    if (InpBothDirections && close < lowest)
    {
        if (!InpUseTrendFilter) return -1;
        double ema = ReadBuffer1(ctx.trendEmaHandle, 0, 1);
        return (close < ema) ? -1 : 0;
    }
    return 0;
}

bool MomentumAgrees(const ApexSymbolCtx &ctx, const int signal)
{
    const string sym = ctx.name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    double open = iOpen(sym, tf, 1);
    double close = iClose(sym, tf, 1);
    double high = iHigh(sym, tf, 1);
    double low = iLow(sym, tf, 1);
    double range = high - low;
    if (range <= 0) return false;
    double bodyPct = MathAbs(close - open) / range * 100.0;
    if (bodyPct < InpMinBodyPercent) return false;

    long vols[];
    ArraySetAsSeries(vols, true);
    int need = InpVolumeSmaPeriod + 1;
    if (CopyTickVolume(sym, tf, 1, need, vols) != need) return false;
    double volAvg = 0.0;
    for (int i = 1; i <= InpVolumeSmaPeriod; i++) volAvg += (double)vols[i];
    volAvg /= InpVolumeSmaPeriod;
    if (volAvg <= 0 || (double)vols[0] < volAvg * InpVolumeSpike) return false;

    double macdMain = ReadBuffer1(ctx.macdHandle, 0, 1);
    double macdSignal = ReadBuffer1(ctx.macdHandle, 1, 1);
    if (signal > 0 && macdMain <= macdSignal) return false;
    if (signal < 0 && macdMain >= macdSignal) return false;
    return true;
}

int MomentumSignal(const ApexSymbolCtx &ctx)
{
    const string sym = ctx.name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    double open = iOpen(sym, tf, 1);
    double close = iClose(sym, tf, 1);
    double high = iHigh(sym, tf, 1);
    double low = iLow(sym, tf, 1);
    double range = high - low;
    if (range <= 0) return 0;

    bool bull = close > open;
    bool bear = close < open;
    if (!bull && !bear) return 0;

    double macdMain1 = ReadBuffer1(ctx.macdHandle, 0, 1);
    double macdSig1 = ReadBuffer1(ctx.macdHandle, 1, 1);
    double macdMain2 = ReadBuffer1(ctx.macdHandle, 0, 2);
    double macdSig2 = ReadBuffer1(ctx.macdHandle, 1, 2);

    bool macdUp = (macdMain1 > macdSig1 && macdMain2 <= macdSig2);
    bool macdDown = (macdMain1 < macdSig1 && macdMain2 >= macdSig2);

    double emaFast = ReadBuffer1(ctx.emaFastHandle, 0, 1);
    double emaSlow = ReadBuffer1(ctx.emaSlowHandle, 0, 1);
    bool trendUp = emaFast > emaSlow;
    bool trendDown = emaFast < emaSlow;

    if (InpUseHtfBias && ctx.htfEmaHandle != INVALID_HANDLE)
    {
        datetime barTime = iTime(sym, tf, 1);
        int htfShift = iBarShift(sym, InpHtf, barTime, false);
        if (htfShift >= 0)
        {
            double bias = ReadBuffer1(ctx.htfEmaHandle, 0, htfShift);
            if (bias != 0)
            {
                trendUp = trendUp && close > bias;
                trendDown = trendDown && close < bias;
            }
        }
    }

    if (bull && macdUp && trendUp) return 1;
    if (bear && macdDown && trendDown) return -1;
    return 0;
}

bool QualityFiltersPass(const ApexSymbolCtx &ctx, const int signal, const double atr)
{
    const string sym = ctx.name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    if (InpAtrRegimePct > 0 && atr > 0)
    {
        double buf[];
        ArraySetAsSeries(buf, true);
        int count = (int)MathMin(100, InpAtrPeriod + 100);
        if (CopyBuffer(ctx.atrHandle, 0, 1, count, buf) == count)
        {
            double sorted[];
            ArrayResize(sorted, count);
            for (int i = 0; i < count; i++) sorted[i] = buf[i];
            ArraySort(sorted);
            int idx = (int)MathCeil(count * InpAtrRegimePct / 100.0) - 1;
            if (idx < 0) idx = 0;
            if (atr < sorted[idx])
            {
                PrintFormat("[Skip][%s] signal ignored: ATR below %.0fth percentile", ctx.name, InpAtrRegimePct);
                return false;
            }
        }
    }

    double high = iHigh(sym, tf, 1);
    double low = iLow(sym, tf, 1);
    double barRange = high - low;
    if (InpExpansionAtrPct > 0 && atr > 0 && barRange < InpExpansionAtrPct / 100.0 * atr)
    {
        PrintFormat("[Skip][%s] signal ignored: bar range %.0f%% of ATR < %.0f%%",
                    ctx.name, atr > 0 ? 100.0 * barRange / atr : 0.0, InpExpansionAtrPct);
        return false;
    }

    if (InpMaxChaseAtr > 0 && atr > 0)
    {
        double highs[], lows[];
        ArraySetAsSeries(highs, true);
        ArraySetAsSeries(lows, true);
        if (CopyHigh(sym, tf, 2, InpEntryLookback, highs) == InpEntryLookback
            && CopyLow(sym, tf, 2, InpEntryLookback, lows) == InpEntryLookback)
        {
            double highest = highs[ArrayMaximum(highs)];
            double lowest = lows[ArrayMinimum(lows)];
            double close = iClose(sym, tf, 1);
            double chase = (signal > 0) ? close - highest : lowest - close;
            if (chase > InpMaxChaseAtr * atr)
            {
                PrintFormat("[Skip][%s] signal ignored: chase %.2f ATR > %.2f", ctx.name, chase / atr, InpMaxChaseAtr);
                return false;
            }
        }
    }
    return true;
}

// ------------------------- Order Block (SMC) engine -------------------------
// B1-B2-B3 pattern from OrderBlockMax: B1 = counter-trend candle two bars
// ago, B3 = displacement candle that gaps above B1's high (bullish) — the
// gap is the FVG/imbalance. Zone = B1 candle range. Entry on CHoCH: after
// price retests the zone, a close beyond the most recent swing point
// on the trigger timeframe confirms the change of character. Zones are
// detected on the entry timeframe; entries trigger on InpObTriggerTf.
// SL is structural (beyond the zone).

void ObUpdateZones(const int ctxIdx, const ENUM_TIMEFRAMES tf)
{
    datetime closedTime = iTime(g_ctx[ctxIdx].name, tf, 1);
    for (int i = 0; i < MAX_OB_ZONES; i++)
    {
        if (!g_obActive[i] || g_obCtx[i] != ctxIdx) continue;

        if (InpObMaxZoneAgeBars > 0
            && (closedTime - g_obCreated[i]) > (long)InpObMaxZoneAgeBars * PeriodSeconds(InpTimeframe))
        {
            g_obActive[i] = false;
            continue;
        }

        double close = iClose(g_ctx[ctxIdx].name, tf, 1);
        if (g_obBull[i] && close < g_obBottom[i]) { g_obActive[i] = false; continue; }
        if (!g_obBull[i] && close > g_obTop[i]) { g_obActive[i] = false; continue; }

        if (!g_obRetested[i])
        {
            double low = iLow(g_ctx[ctxIdx].name, tf, 1);
            double high = iHigh(g_ctx[ctxIdx].name, tf, 1);
            if (g_obBull[i] && low <= g_obTop[i] && low >= g_obBottom[i]) g_obRetested[i] = true;
            if (!g_obBull[i] && high >= g_obBottom[i] && high <= g_obTop[i]) g_obRetested[i] = true;
        }
    }
}

void ObDetect(const int ctxIdx, const double atr)
{
    if (atr <= 0) return;
    const string sym = g_ctx[ctxIdx].name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    for (int i = 0; i < MAX_OB_ZONES; i++)
        if (g_obActive[i] && g_obCtx[i] == ctxIdx) return;

    double open1 = iOpen(sym, tf, 3), close1 = iClose(sym, tf, 3);
    double high1 = iHigh(sym, tf, 3), low1 = iLow(sym, tf, 3);
    double open3 = iOpen(sym, tf, 1), close3 = iClose(sym, tf, 1);
    double high3 = iHigh(sym, tf, 1), low3 = iLow(sym, tf, 1);

    bool bullOb = (close1 < open1 && close3 > open3 && high1 < low3);
    bool bearOb = (close1 > open1 && close3 < open3 && low1 > high3);
    if (!bullOb && !bearOb) return;

    double impulseRange = high3 - low3;
    if (impulseRange <= 0) return;
    double impulseBodyPct = MathAbs(close3 - open3) / impulseRange * 100.0;

    int score = 0;
    double ema = ReadBuffer1(g_ctx[ctxIdx].trendEmaHandle, 0, 1);
    if (InpUseTrendFilter)
    {
        if (bullOb && close3 > ema) score++;
        if (bearOb && close3 < ema) score++;
    }
    else score++;
    if (impulseRange >= InpObImpulseAtrMult * atr) score++;
    if (impulseBodyPct >= InpObImpulseBodyPct) score++;

    double highs[], lows[];
    ArraySetAsSeries(highs, true);
    ArraySetAsSeries(lows, true);
    if (CopyHigh(sym, tf, 2, 20, highs) == 20 && CopyLow(sym, tf, 2, 20, lows) == 20)
    {
        double hh = highs[ArrayMaximum(highs)];
        double ll = lows[ArrayMinimum(lows)];
        if (bullOb && close3 > hh) score++;
        if (bearOb && close3 < ll) score++;
    }

    if (score < InpObMinScore) return;

    int slot = ObFindFreeSlot();
    if (slot < 0) return;

    g_obActive[slot] = true;
    g_obBull[slot] = bullOb;
    g_obCtx[slot] = ctxIdx;
    g_obTop[slot] = high1;
    g_obBottom[slot] = low1;
    g_obCreated[slot] = iTime(sym, tf, 3);
    g_obRetested[slot] = false;
    PrintFormat("[%s] OB zone %s (%d/4 stars): %.5f - %.5f", sym, bullOb ? "bullish" : "bearish", score, low1, high1);
}

double ObSwingHighMql(const int ctxIdx, const ENUM_TIMEFRAMES tf)
{
    const string sym = g_ctx[ctxIdx].name;
    for (int shift = 3; shift <= InpObSwingLookback; shift++)
    {
        double h = iHigh(sym, tf, shift);
        if (h > iHigh(sym, tf, shift - 1) && h > iHigh(sym, tf, shift - 2)
            && h > iHigh(sym, tf, shift + 1) && h > iHigh(sym, tf, shift + 2))
            return h;
    }
    return DBL_MAX;
}

double ObSwingLowMql(const int ctxIdx, const ENUM_TIMEFRAMES tf)
{
    const string sym = g_ctx[ctxIdx].name;
    for (int shift = 3; shift <= InpObSwingLookback; shift++)
    {
        double l = iLow(sym, tf, shift);
        if (l < iLow(sym, tf, shift - 1) && l < iLow(sym, tf, shift - 2)
            && l < iLow(sym, tf, shift + 1) && l < iLow(sym, tf, shift + 2))
            return l;
    }
    return -DBL_MAX;
}

int ObCheckEntry(const int ctxIdx, const double atr, const ENUM_TIMEFRAMES tf, double &structuralSl)
{
    structuralSl = 0;

    const string sym = g_ctx[ctxIdx].name;
    double close = iClose(sym, tf, 1);

    for (int i = 0; i < MAX_OB_ZONES; i++)
    {
        if (!g_obActive[i] || g_obCtx[i] != ctxIdx || !g_obRetested[i]) continue;

        if (g_obBull[i])
        {
            if (!InpBothDirections) continue;
            bool trendOk = !InpUseTrendFilter || close > ReadBuffer1(g_ctx[ctxIdx].trendEmaHandle, 0, 1);
            if (trendOk && close > ObSwingHighMql(ctxIdx, tf))
            {
                structuralSl = NormalizeDouble(g_obBottom[i] - InpObSlBufferAtrMult * atr,
                                               (int)SymbolInfoInteger(sym, SYMBOL_DIGITS));
                g_obActive[i] = false;
                return 1;
            }
        }
        else
        {
            if (!InpBothDirections) continue;
            bool trendOk = !InpUseTrendFilter || close < ReadBuffer1(g_ctx[ctxIdx].trendEmaHandle, 0, 1);
            if (trendOk && close < ObSwingLowMql(ctxIdx, tf))
            {
                structuralSl = NormalizeDouble(g_obTop[i] + InpObSlBufferAtrMult * atr,
                                               (int)SymbolInfoInteger(sym, SYMBOL_DIGITS));
                g_obActive[i] = false;
                return -1;
            }
        }
    }
    return 0;
}

// ------------------------- Trade execution -------------------------

void OpenTrade(const ApexSymbolCtx &ctx, const int signal, const double atr, const double structuralSl = 0.0)
{
    const string sym = ctx.name;
    bool isBuy = (signal > 0);

    double entry = isBuy ? SymbolInfoDouble(sym, SYMBOL_ASK) : SymbolInfoDouble(sym, SYMBOL_BID);
    double sl;
    if (structuralSl != 0.0)
        sl = structuralSl;
    else
    {
        double slDist = InpSlAtrMult * atr;
        if (slDist <= 0) return;
        sl = isBuy ? entry - slDist : entry + slDist;
    }
    sl = NormalizeDouble(sl, (int)SymbolInfoInteger(sym, SYMBOL_DIGITS));

    double equity = AccountInfoDouble(ACCOUNT_EQUITY);
    double lots = LotsForRisk(sym, slDist, InpRiskPercent, equity);
    if (lots <= 0) return;

    double riskMoney = PositionRiskMoney(sym, entry, sl, lots);
    double targetRisk = equity * InpRiskPercent / 100.0;
    if (riskMoney > targetRisk * 1.5)
    {
        PrintFormat("[Skip][%s] min volume risk %.2f > target %.2f", sym, riskMoney, targetRisk);
        return;
    }

    bool ok = isBuy
        ? trade.Buy(lots, sym, 0.0, sl, 0.0, "APEX")
        : trade.Sell(lots, sym, 0.0, sl, 0.0, "APEX");

    if (ok)
        PrintFormat("[%s] Opened %s %.2f lots @ %.5f SL %.5f risk %.2f",
                    sym, isBuy ? "BUY" : "SELL", lots, entry, sl, riskMoney);
    else
        PrintFormat("[%s] Order failed: %d %s", sym, trade.ResultRetcode(), trade.ResultRetcodeDescription());
}

// ------------------------- Position management -------------------------

double BestMoveFor(const ulong ticket, const bool isBuy, const double quote)
{
    string gv = BEST_GV_PREFIX + IntegerToString((long)ticket);
    if (GlobalVariableCheck(gv))
    {
        double stored = GlobalVariableGet(gv);
        return isBuy ? MathMax(stored, quote) : MathMin(stored, quote);
    }
    GlobalVariableSet(gv, quote);
    return quote;
}

void ManagePosition(const int index)
{
    ulong ticket; string symbol; long type; double entry, sl, tp, volume, profit; datetime entryTime;
    if (!SelectBotPosition(index, ticket, symbol, type, entry, sl, tp, volume, profit, entryTime)) return;

    int ci = CtxIndex(symbol);
    if (ci < 0) return;
    ApexSymbolCtx ctx = g_ctx[ci];

    bool isBuy = (type == POSITION_TYPE_BUY);
    double quote = isBuy ? SymbolInfoDouble(symbol, SYMBOL_BID) : SymbolInfoDouble(symbol, SYMBOL_ASK);
    double atr = AtrAt(ctx);
    if (atr <= 0) return;

    double pipSize = PipSizeOf(symbol);
    int digits = (int)SymbolInfoInteger(symbol, SYMBOL_DIGITS);

    if (InpMaxDurationBars > 0)
    {
        int tfSeconds = PeriodSeconds(InpTimeframe);
        if (tfSeconds > 0 && (TimeCurrent() - entryTime) >= (ulong)((long)InpMaxDurationBars * tfSeconds))
        {
            if (trade.PositionClose(ticket))
                PrintFormat("[%s] max duration exit #%I64u", symbol, ticket);
            return;
        }
    }

    double riskPerUnit = (sl > 0) ? MathAbs(entry - sl) : atr * InpSlAtrMult;

    // breakeven at 1R
    if (InpBreakevenTriggerR > 0 && sl > 0)
    {
        bool reached = isBuy ? quote >= entry + riskPerUnit * InpBreakevenTriggerR
                             : quote <= entry - riskPerUnit * InpBreakevenTriggerR;
        bool behind = isBuy ? sl < entry : sl > entry;
        if (reached && behind)
        {
            double be = NormalizeDouble(isBuy ? entry + pipSize : entry - pipSize, digits);
            if (!trade.PositionModify(ticket, be, tp))
                PrintFormat("[%s] BE modify failed #%I64u: %d", symbol, ticket, trade.ResultRetcode());
        }
    }

    // partial at 1R
    if (InpPartialClosePercent > 0 && sl > 0)
    {
        bool hit = isBuy ? quote >= entry + riskPerUnit : quote <= entry - riskPerUnit;
        if (hit)
        {
            string partialGv = "APEX_PART_" + IntegerToString((long)ticket);
            if (!GlobalVariableCheck(partialGv))
            {
                double step = SymbolInfoDouble(symbol, SYMBOL_VOLUME_STEP);
                if (step <= 0) step = 0.01;
                double minLot = SymbolInfoDouble(symbol, SYMBOL_VOLUME_MIN);
                double closeLots = MathFloor(volume * InpPartialClosePercent / 100.0 / step) * step;
                if (closeLots >= minLot && closeLots < volume)
                {
                    if (!trade.PositionClosePartial(ticket, closeLots))
                    {
                        PrintFormat("[%s] partial close failed #%I64u: %d", symbol, ticket, trade.ResultRetcode());
                        return;
                    }
                }
                GlobalVariableSet(partialGv, 1);
                PrintFormat("[%s] 1R partial: closed %.0f%%", symbol, InpPartialClosePercent);
            }
        }
    }

    // trailing stop: chandelier stage 1, fixed-gap stage 2 at +2R
    double trail = isBuy ? quote - InpChandelierAtrMult * atr : quote + InpChandelierAtrMult * atr;

    if (InpTightenAt2R)
    {
        double best = BestMoveFor(ticket, isBuy, quote);
        double favorable = isBuy ? best - entry : entry - best;
        if (riskPerUnit > 0 && favorable >= 2.0 * riskPerUnit)
        {
            double gap = InpTightTrailGapPips * pipSize;
            double raw = isBuy ? best - gap : best + gap;
            double candidate = isBuy ? MathMax(raw, entry) : MathMin(raw, entry);
            candidate = NormalizeDouble(candidate, digits);
            if (isBuy ? candidate < trail : candidate > trail)
                trail = candidate;
        }
    }

    trail = NormalizeDouble(trail, digits);
    if (sl > 0)
    {
        double minImprove = MathMax(pipSize, atr * InpTrailStepAtrPct / 100.0);
        bool improves = isBuy ? trail > sl + minImprove : trail < sl - minImprove;
        if (improves)
        {
            if (!trade.PositionModify(ticket, trail, tp))
                PrintFormat("[%s] trail modify failed #%I64u: %d", symbol, ticket, trade.ResultRetcode());
        }
    }
    else
    {
        if (isBuy ? trail >= quote : trail <= quote) return;
        if (!trade.PositionModify(ticket, trail, tp))
            PrintFormat("[%s] trail set failed #%I64u: %d", symbol, ticket, trade.ResultRetcode());
    }
}

// ------------------------- Basket guards -------------------------

void CloseAllBotPositions(const string reason)
{
    for (int i = PositionsTotal() - 1; i >= 0; i--)
    {
        ulong ticket; string symbol; long type; double entry, sl, tp, volume, profit; datetime entryTime;
        if (!SelectBotPosition(i, ticket, symbol, type, entry, sl, tp, volume, profit, entryTime)) continue;
        trade.PositionClose(ticket);
    }
    PrintFormat("Basket guard: %s — all bot positions closed", reason);
}

bool HandleFridayClose()
{
    MqlDateTime dt;
    TimeToStruct(TimeCurrent(), dt);
    if (dt.day_of_week != 5) return false;
    if (StringLen(InpFridayClose) == 0) return false;
    long secOfDay = (long)(TimeCurrent() % 86400);
    if (secOfDay < ParseTimeToSeconds(InpFridayClose)) return false;
    if (CountBotPositions() == 0) return false;
    CloseAllBotPositions("Friday close-out");
    return true;
}

bool HandleBasketGuards()
{
    double floating = FloatingBasketPnl();
    int positions = CountBotPositions();
    if (positions == 0) return false;

    if (InpBasketProfitLockPct > 0 && g_dayStartEquity > 0
        && floating >= g_dayStartEquity * InpBasketProfitLockPct / 100.0)
    {
        CloseAllBotPositions(StringFormat("profit lock %.2f >= %.2f", floating, g_dayStartEquity * InpBasketProfitLockPct / 100.0));
        return true;
    }

    if (DailyLossExceeded())
    {
        if (InpCloseAllOnDailyLoss)
            CloseAllBotPositions("daily loss limit breached");
        return true;
    }

    if (EquityStopBreached())
    {
        CloseAllBotPositions("equity trailing stop breached");
        g_peakEquity = AccountInfoDouble(ACCOUNT_EQUITY);
        GlobalVariableSet(PEAK_GV_PREFIX + IntegerToString(InpMagic), g_peakEquity);
        return true;
    }
    return false;
}

// ------------------------- Bar pipeline -------------------------

void ChannelExitCheck(const ApexSymbolCtx &ctx)
{
    if (!InpUseChannelExit) return;
    const string sym = ctx.name;
    const ENUM_TIMEFRAMES tf = InpTimeframe;

    double highs[], lows[];
    ArraySetAsSeries(highs, true);
    ArraySetAsSeries(lows, true);
    if (CopyHigh(sym, tf, 2, InpExitLookback, highs) != InpExitLookback) return;
    if (CopyLow(sym, tf, 2, InpExitLookback, lows) != InpExitLookback) return;
    double highest = highs[ArrayMaximum(highs)];
    double lowest = lows[ArrayMinimum(lows)];
    double close = iClose(sym, tf, 1);

    for (int i = PositionsTotal() - 1; i >= 0; i--)
    {
        ulong ticket; string symbol; long type; double entry, sl, tp, volume, profit; datetime entryTime;
        if (!SelectBotPosition(i, ticket, symbol, type, entry, sl, tp, volume, profit, entryTime)) continue;
        if (symbol != sym) continue;
        bool exit = (type == POSITION_TYPE_BUY) ? close < lowest : close > highest;
        if (!exit) continue;
        if (trade.PositionClose(ticket))
            PrintFormat("[%s] channel exit #%I64u", sym, ticket);
    }
}

void TryEnter(const ApexSymbolCtx &ctx, const double atr)
{
    datetime now = TimeCurrent();
    if (!EntriesAllowedNow(ctx, now)) return;
    if (now < ctx.cooldownUntil) return;
    if (CountBotPositions(ctx.name) >= InpMaxPositionsPerSymbol) return;
    if (CountBotPositions() >= InpMaxPositionsTotal) return;
    if (atr <= 0) return;

    double bid = SymbolInfoDouble(ctx.name, SYMBOL_BID);
    double ask = SymbolInfoDouble(ctx.name, SYMBOL_ASK);
    double pipSize = PipSizeOf(ctx.name);
    if (pipSize <= 0) return;
    double spreadAtrPct = 100.0 * ((ask - bid) / pipSize) / (atr / pipSize);
    if (spreadAtrPct > InpMaxSpreadAtrPct)
    {
        PrintFormat("[Skip][%s] spread %.1f%% of ATR > cap %.0f%%", ctx.name, spreadAtrPct, InpMaxSpreadAtrPct);
        return;
    }

    int signal = 0;
    double structuralSl = 0.0;
    if (InpStrategy == STRATEGY_ORDERBLOCK)
    {
        int ci = CtxIndex(ctx.name);
        ObUpdateZones(ci, InpTimeframe);
        ObDetect(ci, atr);
        return;
    }
    else
    {
        if (InpStrategy == STRATEGY_DONCHIAN || InpStrategy == STRATEGY_CONFLUENCE)
        {
            signal = DonchianSignal(ctx, atr, iTime(ctx.name, InpTimeframe, 1));
            if (signal != 0 && InpStrategy == STRATEGY_CONFLUENCE && !MomentumAgrees(ctx, signal))
                signal = 0;
        }
        if (signal == 0 && InpStrategy == STRATEGY_MOMENTUM)
            signal = MomentumSignal(ctx);
        if (signal == 0) return;

        if (InpStrategy != STRATEGY_MOMENTUM && !QualityFiltersPass(ctx, signal, atr)) return;
    }

    if (!HeatAllows(ctx, InpRiskPercent)) return;

    OpenTrade(ctx, signal, atr, structuralSl);
}

void ProcessSymbolBar(ApexSymbolCtx &ctx)
{
    datetime currentBar = iTime(ctx.name, InpTimeframe, 0);
    if (currentBar == 0 || currentBar == ctx.lastClosedBarTime) return;
    ctx.lastClosedBarTime = currentBar;

    int bars = Bars(ctx.name, InpTimeframe);
    int warmup = MathMax(InpEntryLookback, MathMax(InpTrendEmaPeriod, MathMax(InpEmaSlow, InpVolumeSmaPeriod))) + 10;
    if (bars < warmup) return;

    ChannelExitCheck(ctx);

    double atr = AtrAt(ctx);
    TryEnter(ctx, atr);
}

void ProcessObTriggerBar(const int ctxIdx)
{
    const string sym = g_ctx[ctxIdx].name;
    datetime cur = iTime(sym, InpObTriggerTf, 0);
    if (cur == 0 || cur == g_ctx[ctxIdx].lastTrigBarTime) return;
    g_ctx[ctxIdx].lastTrigBarTime = cur;

    if (Bars(sym, InpObTriggerTf) < InpObSwingLookback + 5) return;
    if (!EntriesAllowedNow(g_ctx[ctxIdx], TimeCurrent())) return;
    if (TimeCurrent() < g_ctx[ctxIdx].cooldownUntil) return;
    if (CountBotPositions(sym) >= InpMaxPositionsPerSymbol) return;
    if (CountBotPositions() >= InpMaxPositionsTotal) return;

    ObUpdateZones(ctxIdx, InpObTriggerTf);

    double atr = AtrAt(g_ctx[ctxIdx]);
    if (atr <= 0) return;

    double bid = SymbolInfoDouble(sym, SYMBOL_BID);
    double ask = SymbolInfoDouble(sym, SYMBOL_ASK);
    double pipSize = PipSizeOf(sym);
    if (pipSize <= 0) return;
    double spreadAtrPct = 100.0 * ((ask - bid) / pipSize) / (atr / pipSize);
    if (spreadAtrPct > InpMaxSpreadAtrPct)
    {
        PrintFormat("[Skip][%s] spread %.1f%% of ATR > cap %.0f%%", sym, spreadAtrPct, InpMaxSpreadAtrPct);
        return;
    }

    double structuralSl = 0.0;
    int signal = ObCheckEntry(ctxIdx, atr, InpObTriggerTf, structuralSl);
    if (signal == 0) return;
    if (!HeatAllows(g_ctx[ctxIdx], InpRiskPercent)) return;

    OpenTrade(g_ctx[ctxIdx], signal, atr, structuralSl);
}

// ------------------------- Lifecycle -------------------------

int OnInit()
{
    trade.SetExpertMagicNumber(InpMagic);
    trade.SetDeviationInPoints(30);

    string names[];
    int n = StringSplit(InpSymbols, ',', names);
    if (n <= 0)
    {
        Print("FATAL: no symbols configured");
        return INIT_PARAMETERS_INCORRECT;
    }

    ArrayResize(g_ctx, 0);
    g_symbolCount = 0;
    for (int i = 0; i < n; i++)
    {
        StringTrimLeft(names[i]);
        StringTrimRight(names[i]);
        if (StringLen(names[i]) == 0) continue;
        if (!SymbolSelect(names[i], true))
        {
            PrintFormat("WARNING: symbol '%s' not found at this broker — skipped", names[i]);
            continue;
        }

        ApexSymbolCtx ctx;
        ctx.name = names[i];
        ctx.bucket = ClassifyBucket(names[i]);
        ctx.lastClosedBarTime = 0;
        ctx.cooldownUntil = 0;
        ctx.lastTrigBarTime = 0;
        ctx.atrHandle = iATR(names[i], InpTimeframe, InpAtrPeriod);
        ctx.trendEmaHandle = iMA(names[i], InpTimeframe, InpTrendEmaPeriod, 0, MODE_EMA, PRICE_CLOSE);
        ctx.emaFastHandle = iMA(names[i], InpTimeframe, InpEmaFast, 0, MODE_EMA, PRICE_CLOSE);
        ctx.emaSlowHandle = iMA(names[i], InpTimeframe, InpEmaSlow, 0, MODE_EMA, PRICE_CLOSE);
        ctx.macdHandle = iMACD(names[i], InpTimeframe, InpMacdFast, InpMacdSlow, InpMacdSignal, PRICE_CLOSE);
        ctx.htfEmaHandle = INVALID_HANDLE;
        if (InpUseHtfBias)
            ctx.htfEmaHandle = iMA(names[i], InpHtf, InpHtfEmaPeriod, 0, MODE_EMA, PRICE_CLOSE);

        if (ctx.atrHandle == INVALID_HANDLE || ctx.macdHandle == INVALID_HANDLE
            || ctx.trendEmaHandle == INVALID_HANDLE || ctx.emaFastHandle == INVALID_HANDLE
            || ctx.emaSlowHandle == INVALID_HANDLE)
        {
            PrintFormat("WARNING: indicator handles failed for '%s' — skipped", names[i]);
            continue;
        }

        int size = ArraySize(g_ctx);
        ArrayResize(g_ctx, size + 1);
        g_ctx[size] = ctx;
        g_symbolCount = size + 1;

        PrintFormat("Watching %s [%s]", names[i], ctx.bucket);
    }

    if (g_symbolCount == 0)
    {
        Print("FATAL: no valid symbols to trade");
        return INIT_PARAMETERS_INCORRECT;
    }

    string peakKey = PEAK_GV_PREFIX + IntegerToString(InpMagic);
    if (GlobalVariableCheck(peakKey))
        g_peakEquity = GlobalVariableGet(peakKey);
    if (g_peakEquity <= 0) g_peakEquity = AccountInfoDouble(ACCOUNT_EQUITY);

    g_currentDay = TimeCurrent() - (TimeCurrent() % 86400);
    g_dayStartEquity = AccountInfoDouble(ACCOUNT_BALANCE);
    ObResetAll();

    EventSetTimer(1);
    PrintFormat("ApexMultiAssetBot MT5 started: %d symbols, mode %d, risk %.2f%%/trade, heat cap %.2f%%, equity stop %.2f%%",
                g_symbolCount, (int)InpStrategy, InpRiskPercent, InpMaxHeatPercent, InpEquityTrailStopPct);
    return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
    EventKillTimer();
}

void RunEngine()
{
    UpdateDailyWindow();
    TrackEquityPeak();

    if (HandleFridayClose()) return;
    if (HandleBasketGuards()) return;

    for (int i = PositionsTotal() - 1; i >= 0; i--)
        ManagePosition(i);

    for (int s = 0; s < g_symbolCount; s++)
    {
        if (InpStrategy == STRATEGY_ORDERBLOCK)
            ProcessObTriggerBar(s);
        if (TimeCurrent() < g_ctx[s].cooldownUntil) continue;
        ProcessSymbolBar(g_ctx[s]);
    }
}

void OnTimer()
{
    RunEngine();
}

void OnTick()
{
    RunEngine();
}

void OnTradeTransaction(const MqlTradeTransaction &trans, const MqlTradeRequest &request, const MqlTradeResult &result)
{
    if (trans.type != TRADE_TRANSACTION_DEAL_ADD) return;
    if (!HistoryDealSelect(trans.deal)) return;
    if (HistoryDealGetInteger(trans.deal, DEAL_MAGIC) != InpMagic) return;
    if (HistoryDealGetInteger(trans.deal, DEAL_ENTRY) != DEAL_ENTRY_OUT) return;

    ulong positionId = (ulong)HistoryDealGetInteger(trans.deal, DEAL_POSITION_ID);
    GlobalVariableDel(BEST_GV_PREFIX + IntegerToString((long)positionId));
    GlobalVariableDel("APEX_PART_" + IntegerToString((long)positionId));

    string symbol = HistoryDealGetString(trans.deal, DEAL_SYMBOL);
    int ci = CtxIndex(symbol);
    if (ci >= 0 && InpCooldownBars > 0)
        g_ctx[ci].cooldownUntil = TimeCurrent() + InpCooldownBars * PeriodSeconds(InpTimeframe);

    double net = HistoryDealGetDouble(trans.deal, DEAL_PROFIT)
               + HistoryDealGetDouble(trans.deal, DEAL_SWAP)
               + HistoryDealGetDouble(trans.deal, DEAL_COMMISSION);
    PrintFormat("CLOSED %s #%I64u net %.2f", symbol, positionId, net);
}
// ============================================================================
