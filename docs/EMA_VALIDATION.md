# Validate 8EMA / 24EMA in ATAS (v3.4.2)

1. Add the indicator to a new chart. Under **SET > EMA**, confirm `EMA overlay`, `8 EMA`, and `24 EMA` are all `ON`. For older saved instances re-enable them explicitly.
2. Open a separate chart for the exact same instrument, for example **NQ 1H**, and add ATAS native EMA(8), EMA(24), both based on Close.
3. In HTF Side Candles, enable the 1H group while keeping any parent chart TF (for example NQ 5m). Compare the values. They should follow the same recurrence and TF source.
4. A `~` prefix means an EMA value has insufficient warm-up (less than 40 closed bars for EMA8 or 120 for EMA24). The 30-trading-day subscription history may be shorter than the native chart history, especially at 4H or Daily, so numerical equality is not guaranteed.
5. If no value is shown, read the chart's `EMA: N/8 HTF bars` or `24EMA N/24 HTF` hint. Confirm the instrument, TF, historical-data subscription and the current chart's visible price range.
6. On a chart with little available history the 24EMA will not be fabricated before at least 24 subscribed HTF candles are available.

Source calculation uses the EMA recurrence published at https://github.com/AtasPlatform/Indicators/blob/Develop/Technical/EMA.cs.
