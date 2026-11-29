"""Independent GLBX.MDP3 event publication and 15-second candles, in wire-price units."""

from dataclasses import dataclass, field
from datetime import date
from pathlib import Path
import warnings


SECOND = 1_000_000_000
INTERVAL = 15 * SECOND
DAY = 86_400 * SECOND


@dataclass
class Print:
    time: int
    record: int
    price: int
    size: int

    def values(self):
        return {"record": self.record, "price": self.price, "size": self.size}


@dataclass
class Bucket:
    first: Print
    last: Print
    high: int
    low: int
    volume: int
    first_source: int
    last_publication: int

    def add(self, trade, close):
        if (trade.time, trade.record) < (self.first.time, self.first.record):
            self.first = trade
        if (trade.time, trade.record) > (self.last.time, self.last.record):
            self.last = trade
        self.high = max(self.high, trade.price)
        self.low = min(self.low, trade.price)
        self.volume += trade.size
        self.last_publication = close


class Coverage:
    """Contiguous observed spans. A gap skips the span through the recovery event."""

    def __init__(self, start):
        self.through = start
        self.event_max = 0
        self.recover_at = None
        self.spans = []

    def gap(self, time):
        self.recover_at = max(self.recover_at or 0, self.through, self.event_max, time)
        self.event_max = 0

    def publish(self):
        end = self.event_max
        self.event_max = 0
        if end <= self.through:
            return
        if self.recover_at is not None:
            if end < self.recover_at:
                return
            self.recover_at = None
        elif self.spans and self.spans[-1][1] == self.through:
            self.spans[-1][1] = end
        else:
            self.spans.append([self.through, end])
        self.through = end

    def covers(self, start):
        return any(a <= start and start + INTERVAL <= b for a, b in self.spans)


@dataclass
class Reference:
    instrument: int
    coverage: Coverage
    records: int = 0
    last_complete: int = 0
    publication: dict | None = None
    publication_bucket: int | None = None
    first_trade: Print | None = None
    buckets: dict[int, Bucket] = field(default_factory=dict)
    # First and last completed event seen at each exchange-time bucket (for quiet diagnostics).
    boundaries: dict[int, tuple[int, int]] = field(default_factory=dict)

    def candle(self, start):
        bar = self.buckets.get(start)
        if bar:
            return dict(open=bar.first.price, high=bar.high, low=bar.low, close=bar.last.price, volume=bar.volume)
        return dict(open=None, high=None, low=None, close=None, volume=0 if self.coverage.covers(start) else None)

    def publish(self, pending, record):
        first_event = bool(pending) and self.publication is None
        if first_event:
            self.first_trade = pending[0]
            self.publication_bucket = pending[0].time // INTERVAL * INTERVAL
            before = dict(cursor=self.last_complete, latest=None, candle=self.candle(self.publication_bucket))
        event_time = self.coverage.event_max
        if event_time:
            start = event_time // INTERVAL * INTERVAL
            previous = self.boundaries.get(start)
            self.boundaries[start] = (previous[0] if previous else record, record)
        self.coverage.publish()
        for trade in pending:
            start = trade.time // INTERVAL * INTERVAL
            if start in self.buckets:
                self.buckets[start].add(trade, record)
            else:
                self.buckets[start] = Bucket(trade, trade, trade.price, trade.price, trade.size, trade.record, record)
        if first_event:
            after = dict(cursor=record, latest=pending[-1].values(), candle=self.candle(self.publication_bucket))
            self.publication = dict(before=before, after=after)
        self.last_complete = record

    def source_positions(self, start):
        if bar := self.buckets.get(start):
            return (f"first trade {bar.first_source}, last publication {bar.last_publication}, "
                    f"open trade {bar.first.record}, close trade {bar.last.record}")
        if start in self.boundaries:
            return f"completed records {self.boundaries[start]}"
        before = max((k for k in self.boundaries if k < start), default=None)
        after = min((k for k in self.boundaries if k > start), default=None)
        left = self.boundaries[before][1] if before is not None else 0
        right = self.boundaries[after][0] if after is not None else self.records
        return f"neighboring source records {left}, {right} (EOF {self.records})"


def decode(path: Path, symbol: str, day: date, midnight: int) -> Reference:
    import databento as db
    from databento_dbn import DBNError
    from zstandard import ZstdError

    decoder_errors = (db.BentoError, DBNError, ZstdError)
    try:
        store = db.read_dbn(path)
    except (ValueError, *decoder_errors):
        raise ValueError("The independent decoder could not open the selected DBN recording. "
                         "Check that the daily file is intact and nonempty.") from None
    try:
        return _decode_day(store, symbol, day, midnight)
    except decoder_errors:
        raise ValueError("The independent decoder could not read the selected DBN recording. "
                         "Check that the daily file is intact.") from None


def _decode_day(store, symbol, day, midnight):
    from databento_dbn import F_LAST, F_MAYBE_BAD_BOOK, F_SNAPSHOT, UNDEF_TIMESTAMP

    meta = store.metadata
    if (meta.dataset, str(meta.schema), str(meta.stype_in), str(meta.stype_out)) != (
        "GLBX.MDP3", "mbo", "raw_symbol", "instrument_id"
    ):
        raise ValueError("Expected GLBX.MDP3 MBO with raw-symbol to instrument-ID mappings")
    if not midnight <= meta.start < midnight + DAY:
        raise ValueError(f"Requested UTC day {day} does not contain the recording start {meta.start}")
    ids = {int(m["symbol"]) for m in store.mappings.get(symbol, []) if m["start_date"] <= day < m["end_date"]}
    if len(ids) != 1:
        raise ValueError(f"Expected one mapping for the requested raw symbol on {day}, found {ids}. "
                         "Check the recording metadata and the symbol argument.")
    reference = Reference(ids.pop(), Coverage(meta.start))
    channel = None
    initial_gaps = {}
    pending = []
    last_selected = 0
    with warnings.catch_warnings():
        # The official reader signals an incomplete trailing record with a warning.
        warnings.filterwarnings("error", message=".*truncated or contains an incomplete record.*")
        for record, row in enumerate(store, 1):
            reference.records = record
            flags = row.flags
            time = 0 if flags & F_SNAPSHOT or row.ts_event == UNDEF_TIMESTAMP else row.ts_event
            if row.instrument_id != reference.instrument:
                if flags & F_MAYBE_BAD_BOOK:
                    if channel is None:
                        initial_gaps[row.channel_id] = max(initial_gaps.get(row.channel_id, 0), time)
                    elif channel == row.channel_id:
                        reference.coverage.gap(time)
                continue
            last_selected = record
            if channel is None and row.channel_id in initial_gaps:
                reference.coverage.gap(initial_gaps[row.channel_id])
            channel = row.channel_id
            if flags & F_MAYBE_BAD_BOOK:
                reference.coverage.gap(time)
            reference.coverage.event_max = max(reference.coverage.event_max, time)
            if row.action == "T" and not flags & F_SNAPSHOT:
                pending.append(Print(row.ts_event, record, row.price, row.size))
            if flags & F_LAST:
                reference.publish(pending, record)
                pending.clear()
    if last_selected != reference.last_complete:
        raise ValueError(f"EOF at record {reference.records} inside an unfinished {symbol} event: "
                         f"last selected record {last_selected}, last completed record {reference.last_complete}")
    return reference
