# Let traders bookmark observations before defining a strategy

A trader scanning a day or month of chart history can bookmark a single moment in one action and keep scanning. For example, they can mark each apparent VWAP bounce, then return days later to choose how much of the approach and reaction to replay around each bookmark. At the time of marking, the trader only needs to know that the moment is worth another look. Choosing a replay interval, inspecting the order flow, and defining a strategy can all wait.

Store bookmarks in the database so the trader can close TauTick and return to the same instrument and marked moment. The trader can choose a usual replay lead-in and override it for one replay. With a five-minute lead-in, a 10:15 bookmark opens the [replay view](0005-browse-candles-as-soon-as-ready.md) paused at 10:10. Changing the replay start leaves the bookmark at 10:15.

The trader can annotate the overview with observations and relevant news. For example, a news release can help explain why several bookmarked moves occurred that morning.

If all chart data for the bookmarked moment is unavailable, the owner's initial preference is to keep the bookmark visible. The exact behavior in that case remains open.
