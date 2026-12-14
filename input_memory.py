"""Local semantic memories of accepted words. The index stores vectors, never sentences."""
from collections import defaultdict
from dataclasses import dataclass
import hashlib
import json
from pathlib import Path
import re
import sqlite3
import threading
import time

import numpy as np
from tokenizers import Tokenizer


MODEL_DIR = Path(__file__).resolve().parent / "input" / "vector"
WIDTH = 96
SCOPE_LIMIT = 6000
STORE_LIMIT = 18000
PROTOTYPES = 4
SNAPSHOT_SECONDS = .60


def scope_key(scope):
    return hashlib.blake2b(scope.encode(), digest_size=16).hexdigest()


def unit(vector):
    norm = np.linalg.norm(vector)
    return vector / norm if norm > 1e-8 else vector


class Encoder:
    def __init__(self, directory):
        self.tokenizer = Tokenizer.from_file(str(directory / "tokenizer.json"))
        with np.load(directory / "embeddings.npz", allow_pickle=False) as archive:
            self.weights, self.scales = archive["weights"], archive["scales"]
        if self.weights.ndim != 2 or self.weights.shape[1] != WIDTH or len(self.scales) != len(self.weights):
            raise ValueError("The local embedding model has an unexpected shape")

    def encode(self, text):
        indexes = self.tokenizer.encode(text, add_special_tokens=False).ids[-192:]
        if not indexes:
            return None
        values = self.weights[indexes].astype(np.float32) * self.scales[indexes, None]
        # The suffix gets a modest boost while an earlier topic still has a vote.
        vector = unit(values.mean(axis=0) + .45 * values[-22:].mean(axis=0))
        return vector if vector.any() else None


@dataclass(frozen=True)
class Snapshot:
    words: tuple
    codes: tuple
    vectors: np.ndarray
    weights: np.ndarray
    cues: np.ndarray
    by_word: dict
    read_at: float


class InputMemory:
    def __init__(self, directory, model_directory=MODEL_DIR):
        self.path = directory / "prediction-memory-v1.sqlite3"
        self.model_directory = model_directory
        self._model = None
        self._model_lock = threading.Lock()
        self._lock = threading.RLock()
        self._database = None
        self._snapshots = {}
        self._dirty = set()

    def encode(self, text):
        if self._model is None:
            with self._model_lock:
                if self._model is None:
                    self._model = Encoder(self.model_directory)
        return self._model.encode(text)

    def db(self):
        if self._database is None:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            conn = sqlite3.connect(self.path, timeout=1.2, check_same_thread=False)
            conn.execute("PRAGMA journal_mode=WAL")
            conn.execute("PRAGMA secure_delete=ON")
            conn.executescript("""
                CREATE TABLE IF NOT EXISTS samples (
                    id INTEGER PRIMARY KEY, scope TEXT NOT NULL, word TEXT NOT NULL,
                    code TEXT NOT NULL, vector BLOB NOT NULL, hits INTEGER NOT NULL, seen INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS sample_word ON samples(scope, word, code);
                CREATE INDEX IF NOT EXISTS sample_age ON samples(seen);
                CREATE TABLE IF NOT EXISTS labels (
                    scope TEXT NOT NULL, word TEXT NOT NULL, label TEXT NOT NULL, cues TEXT NOT NULL,
                    vector BLOB NOT NULL, last_hits INTEGER NOT NULL, reviewed INTEGER NOT NULL,
                    PRIMARY KEY(scope, word)
                ) WITHOUT ROWID;
            """)
            self._database = conn
        return self._database

    @staticmethod
    def vector(data):
        return np.frombuffer(data, dtype="<f4", count=WIDTH)

    def learn(self, scope, word, code, vector):
        if vector is None:
            return
        scope = scope_key(scope)
        with self._lock, self.db() as conn:
            rows = conn.execute("SELECT id, vector, hits FROM samples WHERE scope=? AND word=? AND code=?",
                                (scope, word, code)).fetchall()
            closest = max(rows, key=lambda row: float(self.vector(row[1]) @ vector), default=None)
            now = time.time_ns()
            if closest and float(self.vector(closest[1]) @ vector) >= .79:
                val = unit(self.vector(closest[1]) * min(closest[2], 20) + vector)
                conn.execute("UPDATE samples SET vector=?, hits=min(hits+1,9999), seen=? WHERE id=?",
                             (val.astype("<f4", copy=False).tobytes(), now, closest[0]))
            elif len(rows) < PROTOTYPES:
                conn.execute("INSERT INTO samples(scope,word,code,vector,hits,seen) VALUES(?,?,?,?,1,?)",
                             (scope, word, code, vector.astype("<f4", copy=False).tobytes(), now))
                self.trim(conn, scope)
            else:
                weakest = conn.execute(
                    "SELECT id,hits FROM samples WHERE scope=? AND word=? AND code=? ORDER BY hits,seen LIMIT 1",
                    (scope, word, code)).fetchone()
                if weakest[1] <= 2:
                    conn.execute("UPDATE samples SET vector=?, hits=1, seen=? WHERE id=?",
                                 (vector.astype("<f4", copy=False).tobytes(), now, weakest[0]))
            self._dirty.add(scope)

    def trim(self, conn, scope):
        local = conn.execute("SELECT count(*) FROM samples WHERE scope=?", (scope,)).fetchone()[0]
        total = conn.execute("SELECT count(*) FROM samples").fetchone()[0]
        if local > SCOPE_LIMIT:
            conn.execute("DELETE FROM samples WHERE id IN (SELECT id FROM samples WHERE scope=? "
                         "ORDER BY seen LIMIT ?)", (scope, local - SCOPE_LIMIT))
        if (total - max(0, local - SCOPE_LIMIT)) > STORE_LIMIT:
            conn.execute("DELETE FROM samples WHERE id IN (SELECT id FROM samples ORDER BY seen LIMIT ?)",
                         (total - max(0, local - SCOPE_LIMIT) - STORE_LIMIT,))
            self._dirty.update(self._snapshots)
        if local > SCOPE_LIMIT or total > STORE_LIMIT:
            conn.execute("DELETE FROM labels WHERE NOT EXISTS "
                         "(SELECT 1 FROM samples WHERE samples.scope=labels.scope AND samples.word=labels.word)")

    def snapshot(self, scope):
        with self._lock:
            existing = self._snapshots.get(scope)
            now = time.monotonic()
            if existing and (scope not in self._dirty or now-existing.read_at < SNAPSHOT_SECONDS):
                return existing
            rows = self.db().execute("""
                SELECT s.word,s.code,s.vector,s.hits,l.vector FROM samples s
                LEFT JOIN labels l ON l.scope=s.scope AND l.word=s.word WHERE s.scope=?
                ORDER BY s.id
            """, (scope,)).fetchall() if self.path.is_file() else ()
            count = len(rows)
            vectors, cues = np.empty((count, WIDTH), dtype=np.float32), np.zeros((count, WIDTH), dtype=np.float32)
            by_word = defaultdict(list)
            words, codes, hits = [], [], []
            for index, (word, code, vector, accepted, cue) in enumerate(rows):
                by_word[word.casefold()].append(index)
                vectors[index] = self.vector(vector)
                if cue:
                    cues[index] = self.vector(cue)
                words.append(word)
                codes.append(code)
                hits.append(accepted)
            weights = np.minimum(np.log1p(hits), 5).astype(np.float32) * .016
            result = Snapshot(tuple(words), tuple(codes), vectors, weights, cues, dict(by_word), now)
            if len(self._snapshots) >= 12 and scope not in self._snapshots:
                oldest = min(self._snapshots, key=lambda key: self._snapshots[key].read_at)
                self._snapshots.pop(oldest)
                self._dirty.discard(oldest)
            self._snapshots[scope] = result
            self._dirty.discard(scope)
            return result

    def match(self, scope, vector, kind, code="", options=(), suffix=""):
        if vector is None:
            return []
        snapshot = self.snapshot(scope_key(scope))
        if kind == "rank":
            code = code.replace("'", "")
            candidate_indexes = [index for word in options for index in snapshot.by_word.get(word.casefold(), ())
                                 if snapshot.codes[index] and snapshot.codes[index].startswith(code)]
            if not candidate_indexes:
                return []
            indexes = np.asarray(candidate_indexes)
            raw = np.einsum("ij,j->i", snapshot.vectors[indexes], vector)
            cues = np.einsum("ij,j->i", snapshot.cues[indexes], vector)
            weight = snapshot.weights[indexes]
        else:
            indexes = range(len(snapshot.words))
            raw = np.einsum("ij,j->i", snapshot.vectors, vector)
            cues = np.einsum("ij,j->i", snapshot.cues, vector)
            weight = snapshot.weights
        scores = raw + weight + np.maximum(0, cues - .44) * .19
        if not len(raw):
            return []
        qualified = np.arange(len(raw)) if kind == "rank" else np.flatnonzero(raw >= .36)
        order = qualified[np.argsort(-scores[qualified], kind="stable")]
        best = {}
        canonical = {word.casefold(): word for word in options}
        last_clause = next((part for part in reversed(re.split(r"[。！？!?.\n]", suffix)) if part.strip()), "")
        expected_chinese = sum("\u3400" <= char <= "\u9fff" for char in last_clause) >= 2
        for position in order:
            word = snapshot.words[indexes[position]]
            folded = word.casefold()
            repeated = kind == "next" and suffix.endswith(folded) and (
                not folded[0].isascii() or re.search(r"(?<![a-z])" + re.escape(folded) + r"\Z", suffix))
            same_language = not last_clause or expected_chinese != word[0].isascii()
            if repeated or folded in best or (kind == "next" and not same_language):
                continue
            best[folded] = (canonical.get(folded, word), float(scores[position]), float(raw[position]))
            if len(best) >= (2 if kind == "rank" else 4):
                break
        ranked = list(best.values())
        if not ranked:
            return []
        margin = ranked[0][1] - ranked[1][1] if len(ranked) > 1 else 0
        similarity = ranked[0][2]
        if kind == "rank":
            solid = similarity >= .54 and (len(ranked) == 1 or margin >= .05)
            clear_choice = (margin >= .075 and similarity >= .43) or (margin >= .145 and similarity >= .39)
            return [ranked[0][0]] if solid or clear_choice else []
        if similarity < .52 and (similarity < .47 or margin < .061):
            return []
        return [word for word, _, support in ranked[:3] if support >= .46]

    def batch(self, scopes):
        if not scopes or not self.path.is_file():
            return []
        keys = [scope_key(scope) for scope in scopes]
        with self._lock:
            placeholders = ",".join("?" for _ in keys)
            rows = self.db().execute(f"""
                SELECT s.scope,s.word,sum(s.hits) AS total FROM samples s
                LEFT JOIN labels l ON l.scope=s.scope AND l.word=s.word
                WHERE s.scope IN ({placeholders})
                GROUP BY s.scope,s.word
                HAVING total >= 3 AND (l.last_hits IS NULL OR total >= l.last_hits + 6)
                ORDER BY max(s.seen) DESC LIMIT 12
            """, keys).fetchall()
            return rows

    def save_labels(self, batch, labels):
        for n, (scope, word, hits) in enumerate(batch):
            label, cues = labels.get(n, ("", []))
            vector = self.encode(" ".join([label, *cues])) if (label or cues) else None
            with self._lock, self.db() as conn:
                if not conn.execute("SELECT 1 FROM samples WHERE scope=? AND word=?", (scope, word)).fetchone():
                    continue
                conn.execute("INSERT OR REPLACE INTO labels VALUES(?,?,?,?,?,?,?)",
                             (scope, word, label, json.dumps(cues, ensure_ascii=False),
                              vector.astype("<f4", copy=False).tobytes() if vector is not None else b"",
                              hits, time.time_ns()))
                self._dirty.add(scope)

    def state(self):
        with self._lock:
            if not self.path.is_file():
                return {"samples": 0, "organized": 0}
            conn = self.db()
            samples = conn.execute("SELECT count(*) FROM samples").fetchone()[0]
            organized = conn.execute("SELECT count(*) FROM labels WHERE label<>''").fetchone()[0]
            return {"samples": samples, "organized": organized}

    def clear(self):
        with self._lock:
            if self.path.is_file():
                with self.db() as conn:
                    conn.execute("DELETE FROM labels")
                    conn.execute("DELETE FROM samples")
                conn.execute("PRAGMA wal_checkpoint(TRUNCATE)")
            self._snapshots.clear()
            self._dirty.clear()
