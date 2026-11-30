#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
MaxBotKit — healthcheck сопровождения.

Две ступени:

  [A] OpenAPI-дрейф: скачивает официальный OpenAPI MAX Bot API
      (https://github.com/max-messenger/api-schema, master, schema.yaml)
      и сверяет его с контрактом клиента MaxBotKit (expected/contract.json).
      Ловит молчаливые breaking changes MAX: удалённые эндпоинты/параметры/
      поля body, переименованные body-схемы. Новые пути/поля — жёлтый дрейф
      (клиент не сломан, но worth a look).

  [B] Smoke GET /me: живой запрос к API с токеном бота. Проверяет TLS
      (в РФ сервер подписан корнём Минцифры — используется бандл из
      MaxBot:CaCertificates:Path, fallback SSL_CERT_FILE, затем репозиторный
      бандл ops/ca/russian-trusted-root-ca.pem) и валидность токена.

Exit code: 0 = green/yellow (клиент не сломан), 1 = red (breaking или /me упал),
           2 = окружение (нет сети/PyYAML/файлов).

Зависимости: python3, PyYAML (python3 -m pip install pyyaml), доступ в интернет.

Примеры:
  python3 ops/healthcheck/healthcheck.py                       # [A] + [B] если есть MAX_BOT_TOKEN
  MAX_BOT_TOKEN=... python3 ops/healthcheck/healthcheck.py     # полная проверка
  python3 ops/healthcheck/healthcheck.py --spec-file my.yaml   # офлайн-сверка
  python3 ops/healthcheck/healthcheck.py --update-snapshot     # принять новый базовый контракт
"""

import argparse
import json
import os
import ssl
import sys
import tempfile
import urllib.error
import urllib.request
from datetime import datetime
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
EXPECTED = SCRIPT_DIR / "expected" / "contract.json"
DEFAULT_SPEC_URL = "https://raw.githubusercontent.com/max-messenger/api-schema/master/schema.yaml"
DEFAULT_BASE_URL = "https://platform-api2.max.ru"
REPO_CA = REPO_ROOT / "ops" / "ca" / "russian-trusted-root-ca.pem"
UA = "MaxBotKit-Healthcheck/1.0"

# Что MaxBotKit реально шлёт/читает (см. src/MaxBotKit/MaxBotClient.cs, Protocol/).
CLIENT_ENDPOINTS = [
    ("GET", "/me"),
    ("GET", "/updates"),
    ("POST", "/messages"),
    ("PUT", "/messages"),
    ("DELETE", "/messages"),
    ("POST", "/answers"),
]
INBOUND_SCHEMAS = ["UpdateList", "Update", "Message", "MessageBody", "Recipient", "Callback", "User"]


def die(msg, code=2):
    print(f"ОКРУЖЕНИЕ (exit {code}): {msg}")
    sys.exit(code)


def warn(msg):
    print(f"  ! {msg}")


# --------------------------------------------------------------------------
# Stage A: OpenAPI drift
# --------------------------------------------------------------------------

def load_yaml(path):
    try:
        import yaml
    except ImportError:
        die("нет PyYAML. Установите: python3 -m pip install pyyaml")
    with open(path, "r", encoding="utf-8") as f:
        return yaml.safe_load(f)


def fetch_spec(url, ca, timeout):
    dest = Path(tempfile.mkstemp(prefix="maxbotkit-spec-", suffix=".yaml")[1])
    ctx = ssl.create_default_context(cafile=str(ca)) if ca else ssl.create_default_context()
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    try:
        with urllib.request.urlopen(req, context=ctx, timeout=timeout) as r:
            dest.write_bytes(r.read())
    except urllib.error.HTTPError as e:
        die(f"HTTP {e.code} при загрузке spec: {url}")
    except urllib.error.URLError as e:
        die(f"недоступно {url}: {e.reason} (сеть/прокси? для офлайн-режима: --spec-file)")
    return dest


def schema_fields(schemas, name):
    schema = schemas.get(name)
    if not schema:
        return None
    return list(schema.get("properties", {}).keys())


def extract_contract(spec):
    """Выжимает из spec ровно то, что использует клиент MaxBotKit."""
    paths = spec.get("paths", {}) or {}
    schemas = spec.get("components", {}).get("schemas", {}) or {}
    endpoints = {}
    for method, path in CLIENT_ENDPOINTS:
        op = paths.get(path, {}).get(method.lower())
        if op is None:
            continue
        entry = {"params": [p.get("name") for p in op.get("parameters", []) or []]}
        body_ref = (
            op.get("requestBody", {})
            .get("content", {})
            .get("application/json", {})
            .get("schema", {})
            .get("$ref", "")
        )
        if body_ref:
            body = body_ref.rsplit("/", 1)[-1]
            entry["body"] = body
            fields = schema_fields(schemas, body)
            if fields is not None:
                entry["bodyFields"] = fields
        endpoints[f"{method} {path}"] = entry
    inbound = {}
    for name in INBOUND_SCHEMAS:
        fields = schema_fields(schemas, name)
        if fields is not None:
            inbound[name] = fields
    return {
        "schemaVersion": (spec.get("info", {}) or {}).get("version"),
        "endpoints": endpoints,
        "inbound": inbound,
        "allPaths": sorted(paths.keys()),
    }


def compare_contract(expected, current):
    """expected ⊆ current — всё, что клиент использует, должно остаться в spec."""
    breaking, drift = [], []
    if expected.get("schemaVersion") != current.get("schemaVersion"):
        drift.append(f"версия схемы: {expected.get('schemaVersion')} → {current.get('schemaVersion')}")

    for key, exp in expected.get("endpoints", {}).items():
        cur = current.get("endpoints", {}).get(key)
        if cur is None:
            breaking.append(f"эндпоинт {key} исчез из spec")
            continue
        for p in exp.get("params", []):
            if p not in cur.get("params", []):
                breaking.append(f"{key}: удалён параметр \"{p}\" (клиент его шлёт)")
        for p in cur.get("params", []):
            if p not in exp.get("params", []):
                drift.append(f"{key}: новый параметр \"{p}\"")
        if exp.get("body"):
            if exp["body"] != cur.get("body"):
                breaking.append(f"{key}: body-схема переименована {exp['body']} → {cur.get('body')}")
            else:
                for f in exp.get("bodyFields", []):
                    if f not in cur.get("bodyFields", []):
                        breaking.append(f"{key}: удалено поле body \"{f}\"")
                for f in cur.get("bodyFields", []):
                    if f not in exp.get("bodyFields", []):
                        drift.append(f"{key}: новое поле body \"{f}\"")

    for name, exp in expected.get("inbound", {}).items():
        cur = current.get("inbound", {}).get(name)
        if cur is None:
            breaking.append(f"inbound-схема {name} исчезла из spec")
            continue
        for f in exp:
            if f not in cur:
                breaking.append(f"{name}: удалено поле \"{f}\" (клиент его парсит)")
        for f in cur:
            if f not in exp:
                drift.append(f"{name}: новое поле \"{f}\"")

    exp_paths, cur_paths = set(expected.get("allPaths", [])), set(current.get("allPaths", []))
    for p in sorted(exp_paths - cur_paths):
        breaking.append(f"путь {p} удалён из spec")
    for p in sorted(cur_paths - exp_paths):
        drift.append(f"новый путь {p} (клиент его пока не использует)")

    return breaking, drift


def stage_a(args):
    print("[A] Сверка официального OpenAPI MAX с контрактом MaxBotKit")
    if args.spec_file:
        spec_path = Path(args.spec_file)
        if not spec_path.exists():
            die(f"--spec-file: файл не найден: {spec_path}")
        source = f"файл {spec_path}"
    else:
        spec_path = fetch_spec(args.spec_url, None, args.timeout)
        source = args.spec_url

    spec = load_yaml(spec_path)
    current = extract_contract(spec)
    print(f"  spec: {source}, версия схемы: {current['schemaVersion']}, путей: {len(current['allPaths'])}")

    if args.update_snapshot:
        EXPECTED.write_text(json.dumps(current, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"  базовый контракт обновлён → {EXPECTED.relative_to(REPO_ROOT)}")
        return []

    if not EXPECTED.exists():
        die(f"нет базового контракта: {EXPECTED} (запустите со --update-snapshot)")
    expected = json.loads(EXPECTED.read_text(encoding="utf-8"))

    breaking, drift = compare_contract(expected, current)
    for b in breaking:
        print(f"  RED    {b}")
    for d in drift:
        print(f"  YELLOW {d}")
    if not breaking and not drift:
        print("  GREEN  контракт без изменений: все эндпоинты, параметры и поля на месте")
    return breaking, drift


# --------------------------------------------------------------------------
# Stage B: smoke GET /me
# --------------------------------------------------------------------------

def load_config(args):
    cfg = {}
    if args.config:
        path = Path(args.config)
        if not path.exists():
            warn(f"--config: файл не найден: {path} (игнорируем)")
        else:
            try:
                cfg = json.loads(path.read_text(encoding="utf-8"))
            except json.JSONDecodeError as e:
                warn(f"--config: не удалось разобрать JSON ({e}); игнорируем")
    return cfg


def resolve_ca(args, cfg):
    """Порядок: --ca-bundle → MAXBOT_CA_BUNDLE → MaxBot:CaCertificates:Path →
    SSL_CERT_FILE → репозиторный бандл → системное хранилище."""
    if args.ca_bundle:
        p = Path(args.ca_bundle).expanduser()
        if not p.exists():
            die(f"--ca-bundle: файл не найден: {p}")
        return p, "CLI --ca-bundle"
    env = os.environ.get("MAXBOT_CA_BUNDLE", "").strip()
    if env and Path(env).expanduser().exists():
        return Path(env).expanduser(), "env MAXBOT_CA_BUNDLE"
    path_key = ((cfg.get("MaxBot") or {}).get("CaCertificates") or {}).get("Path")
    if isinstance(path_key, str):
        path_key = [path_key]
    for item in path_key or []:
        p = Path(item).expanduser()
        if p.exists():
            return p, "config MaxBot:CaCertificates:Path"
    env = os.environ.get("SSL_CERT_FILE", "").strip()
    if env and Path(env).expanduser().exists():
        return Path(env).expanduser(), "env SSL_CERT_FILE"
    if REPO_CA.exists():
        return REPO_CA, "репозиторный бандл ops/ca/russian-trusted-root-ca.pem"
    return None, "системное хранилище (корень Минцифры, скорее всего, отсутствует)"


def resolve_token(args, cfg):
    if args.token:
        return args.token, "CLI --token"
    for var in ("MAX_BOT_TOKEN", "MaxBot__BotToken"):
        v = os.environ.get(var, "").strip()
        if v:
            return v, f"env {var}"
    v = ((cfg.get("MaxBot") or {}).get("BotToken") or "").strip()
    if v:
        return v, "config MaxBot:BotToken"
    return None, None


def stage_b(args, cfg, ca, ca_label):
    print("[B] Smoke GET /me")
    token, token_label = resolve_token(args, cfg)
    if not token:
        print("  SKIP: токен не задан (MAX_BOT_TOKEN / --token / MaxBot:BotToken в --config)")
        return None
    base = (args.base_url or ((cfg.get("MaxBot") or {}).get("BaseUrl") or DEFAULT_BASE_URL)).rstrip("/")
    print(f"  токен: {token_label}; TLS-бандл: {ca_label}; base: {base}")

    ctx = ssl.create_default_context(cafile=str(ca)) if ca else ssl.create_default_context()
    req = urllib.request.Request(base + "/me", headers={"Authorization": token, "User-Agent": UA})
    try:
        with urllib.request.urlopen(req, context=ctx, timeout=args.timeout) as r:
            data = json.loads(r.read().decode("utf-8", "replace"))
        print(f"  GREEN  HTTP 200 — бот @{data.get('username')} (id {data.get('user_id')})")
        return "green"
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", "replace")[:200]
        if e.code in (401, 403):
            print(f"  RED    HTTP {e.code} — токен отклонён: {body}")
            return "red"
        print(f"  RED    HTTP {e.code} — {body}")
        return "red"
    except urllib.error.URLError as e:
        reason = e.reason
        if isinstance(reason, ssl.SSLError):
            print(f"  RED    TLS: {reason}")
            print("       platform-api2.max.ru подписан корнём «Russian Trusted Root CA» (Минцифры).")
            print("       Пути: MaxBot:CaCertificates:Path в appsettings, env SSL_CERT_FILE,")
            if REPO_CA.exists():
                print(f"       или репозиторный бандл: --ca-bundle {REPO_CA.relative_to(REPO_ROOT)}")
            print("       Подробности: README.md, раздел «TLS в РФ: корень Минцифры».")
        else:
            print(f"  RED    сеть: {reason}")
        return "red"


# --------------------------------------------------------------------------

def main():
    ap = argparse.ArgumentParser(description="MaxBotKit healthcheck (OpenAPI-дрейф + smoke /me)")
    ap.add_argument("--config", help="appsettings.json бота (MaxBot:BotToken, MaxBot:CaCertificates:Path, MaxBot:BaseUrl)")
    ap.add_argument("--ca-bundle", help="PEM-бандл CA (приоритет над всеми)")
    ap.add_argument("--token", help="токен бота для smoke /me (приоритет над env)")
    ap.add_argument("--base-url", help=f"базовый URL API (дефолт {DEFAULT_BASE_URL})")
    ap.add_argument("--spec-url", default=DEFAULT_SPEC_URL)
    ap.add_argument("--spec-file", help="офлайн: путь к локальной копии schema.yaml")
    ap.add_argument("--skip-spec", action="store_true", help="не делать ступень [A]")
    ap.add_argument("--skip-me", action="store_true", help="не делать ступень [B]")
    ap.add_argument("--update-snapshot", action="store_true", help="принять текущий spec как новый базовый контракт")
    ap.add_argument("--timeout", type=int, default=30, help="таймауты, сек (дефолт 30)")
    args = ap.parse_args()

    print(f"MaxBotKit healthcheck — {datetime.now().astimezone().isoformat(timespec='seconds')}")
    cfg = load_config(args)
    ca, ca_label = resolve_ca(args, cfg)
    print(f"  TLS: CA-бандл → {ca_label}")

    breaking, drift = [], []
    if not args.skip_spec:
        breaking, drift = stage_a(args)
    if args.update_snapshot:
        print("\nРАПОРТ: SNAPSHOT — базовый контракт обновлён; закоммитьте expected/contract.json")
        return

    b_result = None
    if not args.skip_me:
        b_result = stage_b(args, cfg, ca, ca_label)

    red = bool(breaking) or b_result == "red"
    if red:
        reasons = []
        if breaking:
            reasons.append(f"{len(breaking)} breaking в OpenAPI (контракт клиента сломан)")
        if b_result == "red":
            reasons.append("smoke /me упал (токен/TLS/сеть)")
        print(f"\nРАПОРТ: RED — {'; '.join(reasons)}. Нужна починка, детали выше.")
        sys.exit(1)
    me_part = {"green": "/me: бот отвечает", None: "/me: SKIP (нет токена)"}[b_result]
    if drift:
        print(f"\nРАПОРТ: YELLOW — дрейф OpenAPI: {len(drift)} пункт(ов), клиент MaxBotKit не сломан; {me_part}.")
    else:
        print(f"\nРАПОРТ: GREEN — OpenAPI: контракт без изменений; {me_part}.")
    sys.exit(0)


if __name__ == "__main__":
    main()
