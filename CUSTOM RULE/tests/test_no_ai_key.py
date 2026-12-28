"""The service must start and author YAML rules without a Groq key; only the AI wizard is off."""
from __future__ import annotations

import asyncio

import pytest


@pytest.fixture
def client_without_key(monkeypatch, tmp_path):
    from app import config, main, rule_store
    from fastapi.testclient import TestClient

    monkeypatch.setenv("GROQ_API_KEY", "")
    monkeypatch.setattr(config, "_maybe_load_dpapi_secrets", lambda: None)
    monkeypatch.setattr(main, "_maybe_load_dpapi_secrets", lambda: None)
    monkeypatch.setattr(rule_store, "_DATA_DIR", tmp_path)
    monkeypatch.setattr(rule_store, "_RULES_FILE", tmp_path / "rules.jsonl")
    monkeypatch.setattr(rule_store, "_REJECTIONS_FILE", tmp_path / "rejections.jsonl")

    async def _must_not_be_called():
        raise AssertionError("model discovery needs a key")

    monkeypatch.setattr(main, "discover_models", _must_not_be_called)
    config.reset_settings()
    with TestClient(main.app) as test_client:
        yield test_client
    config.reset_settings()


def test_service_starts_and_lists_rules_without_a_key(client_without_key):
    assert client_without_key.get("/api/health").status_code == 200
    assert client_without_key.get("/api/rules").status_code == 200


def test_ai_wizard_explains_the_missing_key(client_without_key):
    from app.context_builder import DeploymentContext
    from app.groq_client import NO_API_KEY, parse_rule

    result = asyncio.run(parse_rule("alert when notepad starts", DeploymentContext.model_construct()))
    assert not result.success
    assert result.error == NO_API_KEY
    assert result.budget_used == 0
