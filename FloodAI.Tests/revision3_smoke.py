"""Run Revision 3 HTTP, authorization and migration checks in a disposable PostgreSQL cluster."""

import argparse
import base64
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from multi_basin_smoke import app

PRIOR = "20261126170531_AddHydrologyMetadata"
CURRENT = "20261129041017_AddMultiBasinForecastRegistry"
ASSIGNMENTS = "20261129050415_AddAreaModeratorAssignments"
REMOVAL = "20261129061210_RemoveLegacyHydrology"
LEGACY_TABLES = ("observations", "forecast_models", "forecast_runs", "forecast_values",
                 "station_thresholds", "warning_evaluations")
LEGACY_ROUTES = {
    "/api/v1/stations/{id}/metrics", "/api/v1/stations/{id}/observations", "/api/v1/stations/{id}/models",
    "/api/v1/forecasts/historical", "/api/v1/admin/catalog/observations",
    "/api/v1/admin/catalog/observations/{id}/metadata", "/api/v1/admin/stations/{stationId}/models",
    "/api/v1/admin/stations/{stationId}/models/{version}/status",
    "/api/v1/admin/stations/{stationId}/models/register-van-uc", "/api/v1/admin/stations/{stationId}/thresholds",
    "/api/v1/admin/stations/{stationId}/thresholds/{thresholdId}/status",
}
FLAGS = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "FloodAI.Api/bin/Debug/net10.0/FloodAI.Api.dll"
REGISTRY = ROOT / "FloodAI.Business/Forecasting/forecast-locations.json"


def run(*args, expected=0):
    # On Windows a PostgreSQL child can inherit pg_ctl's output handle. Use a file so
    # reading command output does not wait for the database server to exit.
    with tempfile.TemporaryFile(mode="w+", encoding="utf-8", errors="replace") as log:
        result = subprocess.run(args, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT,
                                creationflags=FLAGS, timeout=90)
        log.seek(0)
        output = log.read()
    if (result.returncode == 0) != (expected == 0):
        raise RuntimeError(f"{args[0]} returned {result.returncode}\n{output}")
    return output.strip()


def call(base, path, status=200, method="GET", body=None, token=None, content_type="application/json"):
    headers = {"Accept": "application/json"}
    if body is not None:
        headers["Content-Type"] = content_type
    if token:
        headers["Authorization"] = f"Bearer {token}"
    data = body if body is None or isinstance(body, bytes) else json.dumps(body).encode()
    req = Request(base + path, data=data, headers=headers, method=method)
    try:
        response = urlopen(req, timeout=20)
    except HTTPError as error:
        response = error
    with response:
        expected = (status,) if isinstance(status, int) else status
        assert response.status in expected, (method, path, response.status, status, response.read())
        raw = response.read()
        if response.headers.get_content_type().startswith("image/"):
            return raw
        return json.loads(raw) if raw else None


def exercise_http(base, sql, output):
    routes = "/api/v1"
    password = "local revision3 smoke test password"

    def api(path, *args, **kwargs):
        return call(base, routes + path, *args, **kwargs)

    def sign_in(name, admin=False):
        email = f"{name}@example.test"
        api("/auth/register", 201, "POST", {"email": email, "password": password, "displayName": name})
        if admin:
            run("dotnet", str(DLL), "--promote-admin", email)
        return api("/auth/login", 200, "POST", {"email": email, "password": password})["accessToken"]

    user = sign_in("author")
    other = sign_in("other")
    admin = sign_in("admin", admin=True)

    assert len(api("/river-basins")) == 5
    assert {item["code"] for item in api("/river-basins?countryCode=VN&areaCode=ha_noi")} == {"song_hong"}
    assert len(api("/river-basins?page=2&pageSize=2")) == 2
    assert api("/river-basins/vu_gia_thu_bon")["basin"]["supportedLocationCount"] == 2
    assert api("/river-basins/song_huong")["basin"]["forecastAvailability"] == "NOT_SUPPORTED"
    api("/river-basins?pageSize=0", 400)
    items = api("/forecast-locations?basinCode=vu_gia_thu_bon&branchCode=thu_bon&status=ACTIVE&capability=GLOFAS_DIRECT")
    assert [item["code"] for item in items] == ["nong_son"]
    assert api("/forecast-locations/nong_son")["availableCapabilities"] == ["GLOFAS_DIRECT"]
    assert api("/forecast-locations/kim_long")["availableCapabilities"] == []
    api("/forecast-locations/unknown", 404)
    api("/flow-forecasts/unknown", 404)
    api("/flow-forecasts/kim_long", 422)
    assert api("/areas/ha_noi/hydrology")["impactStatus"] == "NOT_EVALUATED"
    assert api("/areas/unmapped/hydrology")["mappingStatus"] == "UNMAPPED"
    area = api("/areas?search=revision")[0]
    assert api("/areas?level=PROVINCE")[0]["code"] == area["code"]
    assert api("/areas?parentCode=revision") == []
    assert api("/basins") == []

    api("/me/follows", 401)
    for target in ("BASIN/vu_gia_thu_bon", "FORECAST_LOCATION/nong_son", "AREA/revision"):
        path = "/me/follows/" + target
        with ThreadPoolExecutor(max_workers=2) as pool:
            attempts = [pool.submit(api, path, 204, "PUT", token=user) for _ in range(2)]
            for attempt in attempts:
                attempt.result()
    api("/me/follows/FORECAST_LOCATION/missing", 404, "PUT", token=user)
    api("/me/follows/STATION/a", 400, "PUT", token=user)
    follows = api("/me/follows", token=user)
    assert {item["targetCode"] for item in follows["forecasts"]} == {"vu_gia_thu_bon", "nong_son"}
    assert all(item["available"] for item in follows["forecasts"])
    assert [item["code"] for item in follows["areas"]] == ["revision"]
    assert api("/me/followed-areas", token=user) == follows["areas"]
    assert api("/me/follows", token=other) == {"areas": [], "forecasts": []}
    api("/me/follows/FORECAST_LOCATION/nong_son", 204, "DELETE", token=other)
    assert api("/me/follows", token=user) == follows
    for _ in range(2):
        api("/me/follows/FORECAST_LOCATION/nong_son", 204, "DELETE", token=user)
    assert len(api("/me/follows", token=user)["forecasts"]) == 1

    post = api("/posts", 201, "POST", {
        "areaId": area["id"], "title": "Revision 3", "content": "A test post",
        "postType": "DISCUSSION", "observedAt": datetime.now(timezone.utc).isoformat(),
    }, user)
    assert post["moderationStatus"] == "PENDING"
    post_id = post["id"]
    api(f"/posts/{post_id}", 404)
    comments = f"/posts/{post_id}/comments"
    api(comments, 404, "POST", {"content": "Before approval"}, user)
    api(f"/admin/posts/{post_id}/approve", 403, "POST", {}, other)
    api(f"/admin/posts/{post_id}/approve", 204, "POST", {}, admin)
    assert api(f"/posts/{post_id}")["moderationStatus"] == "APPROVED"
    api(comments, 401, "POST", {"content": "Anonymous content"})
    comment = api(comments, 201, "POST", {"content": "Published content"}, user)
    assert comment["moderationStatus"] == "APPROVED" and comment["publishedAt"] is not None
    comment_id = comment["id"]
    assert api(comments)["items"][0]["id"] == comment_id
    assert api(f"/me/comments/{comment_id}", token=user)["moderationStatus"] == "APPROVED"
    api(f"/me/comments/{comment_id}", 404, token=other)
    api(f"/comments/{comment_id}", 204, "PATCH", {"content": "Updated content"}, user)
    assert api(comments)["items"][0]["content"] == "Updated content"
    hide = f"/admin/comments/{comment_id}/hide"
    api(hide, 403, "POST", {"reason": "Test reason"}, other)
    api(hide, 204, "POST", {"reason": "Test reason"}, admin)
    assert api(comments)["items"] == []
    api(f"/comments/{comment_id}", 204, "PATCH", {"content": "Edited after hiding"}, user)
    assert api(comments)["items"] == []
    assert api(f"/me/comments/{comment_id}", token=user)["moderationStatus"] == "PENDING"
    api(f"/admin/comments/{comment_id}/approve", 204, "POST", {}, admin)
    assert api(comments)["items"][0]["content"] == "Edited after hiding"

    openapi = call(base, "/openapi/v1.json")
    previous = json.loads((ROOT / "docs/openapi.v1.json").read_text(encoding="utf-8-sig"))
    for path, operations in previous["paths"].items():
        if path not in LEGACY_ROUTES:
            assert set(operations) <= set(openapi["paths"][path]), path
    assert LEGACY_ROUTES.isdisjoint(openapi["paths"])
    for route, method in (
        ("/stations/1/observations", "GET"), ("/stations/1/metrics", "GET"),
        ("/stations/1/models", "GET"), ("/forecasts/historical", "POST"),
        ("/admin/catalog/observations", "GET"), ("/admin/stations/1/models", "GET"),
    ):
        api(route, 404, method, token=admin)
    for path in ("/api/v1/moderation/queue", "/api/v1/moderation/reports"):
        assert {"200", "400", "401", "403"} <= openapi["paths"][path]["get"]["responses"].keys()
    assert {"200", "400", "401", "403"} <= openapi["paths"]["/api/v1/admin/users"]["get"]["responses"].keys()
    assert {"200", "401", "403", "404"} <= openapi["paths"]["/api/v1/admin/users/{id}"]["get"]["responses"].keys()
    openapi.pop("servers", None)
    output.write_text(json.dumps(openapi, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    assert sql("SELECT count(*) FROM user_forecast_follows") == "1"
    return sum(len(operations) for operations in openapi["paths"].values())


def exercise_assignments(base, sql):
    def login(name):
        return call(base, "/api/v1/auth/login", method="POST",
                    body={"email": f"{name}@example.test", "password": "local revision3 smoke test password"})

    admin = login("admin")
    author = login("author")
    other = login("other")
    admin_token = admin["accessToken"]
    author_token = author["accessToken"]
    user_id = author["user"]["id"]
    other_id = other["user"]["id"]
    area_id = int(sql("SELECT id FROM areas WHERE code='revision'"))
    other_area_id = int(sql(
        "INSERT INTO areas (code,name,level,is_active) VALUES ('revision_two','Revision Two','PROVINCE',true) RETURNING id"))
    inactive_area_id = int(sql(
        "INSERT INTO areas (code,name,level,is_active) VALUES ('inactive','Inactive','PROVINCE',false) RETURNING id"))
    path = f"/api/v1/admin/areas/{area_id}/moderators"
    target = path + f"/{user_id}"
    call(base, path, 401)
    call(base, path, 403, token=author_token)
    call(base, target, 403, "PUT", token=author_token)
    call(base, target, 403, "DELETE", token=author_token)
    call(base, "/api/v1/admin/areas/999999/moderators", 404, token=admin_token)
    call(base, f"/api/v1/admin/areas/{inactive_area_id}/moderators/{user_id}", 404, "PUT", token=admin_token)
    call(base, path + "/999999", 404, "PUT", token=admin_token)
    call(base, path + f"/{admin['user']['id']}", 404, "PUT", token=admin_token)
    assert call(base, path, token=admin_token) == []

    with ThreadPoolExecutor(max_workers=2) as pool:
        requests = [pool.submit(call, base, target, 204, "PUT", token=admin_token) for _ in range(2)]
        for request in requests:
            request.result()
    assigned = call(base, path, token=admin_token)
    assert len(assigned) == 1
    assert assigned[0]["userId"] == user_id and assigned[0]["assignedById"] == admin["user"]["id"]
    assert assigned[0]["areaId"] == area_id and assigned[0]["assignedAt"]
    assert sql(f"SELECT count(*) FROM area_moderator_assignments WHERE area_id={area_id} AND user_id={user_id}") == "1"
    assert login("author")["user"]["role"] == "USER"
    call(base, path + f"/{other_id}", 204, "PUT", token=admin_token)
    second = f"/api/v1/admin/areas/{other_area_id}/moderators"
    call(base, second + f"/{user_id}", 204, "PUT", token=admin_token)
    assert {entry["userId"] for entry in call(base, path, token=admin_token)} == {user_id, other_id}
    assert [entry["userId"] for entry in call(base, second, token=admin_token)] == [user_id]

    for _ in range(2):
        call(base, target, 204, "DELETE", token=admin_token)
    assert [entry["userId"] for entry in call(base, path, token=admin_token)] == [other_id]
    assert sql(f"SELECT count(*) FROM area_moderator_assignments WHERE user_id={user_id} AND area_id={area_id}"
               f" AND revoked_at IS NOT NULL AND revoked_by_id={admin['user']['id']}") == "1"
    call(base, target, 204, "PUT", token=admin_token)
    assert sql(f"SELECT count(*) FROM area_moderator_assignments WHERE user_id={user_id} AND area_id={area_id}") == "2"


def exercise_scoped_moderation(base, sql):
    def api(path, *args, **kwargs):
        return call(base, "/api/v1" + path, *args, **kwargs)

    def login(name):
        return api("/auth/login", method="POST",
                   body={"email": f"{name}@example.test", "password": "local revision3 smoke test password"})

    api("/auth/register", 201, "POST", {"email": "resident@example.test",
        "password": "local revision3 smoke test password", "displayName": "Resident"})
    resident, first, second, admin = (
        login(name)["accessToken"] for name in ("resident", "author", "other", "admin"))
    province = int(sql("SELECT id FROM areas WHERE code='revision'"))
    outside = int(sql("SELECT id FROM areas WHERE code='revision_two'"))
    child = int(sql(f"INSERT INTO areas (code,name,level,parent_id,is_active) "
                    f"VALUES ('revision_child','Child','DISTRICT',{province},true) RETURNING id"))
    ward = int(sql(f"INSERT INTO areas (code,name,level,parent_id,is_active) "
                   f"VALUES ('revision_ward','Ward','WARD',{child},true) RETURNING id"))
    unassigned = int(sql("INSERT INTO areas (code,name,level,is_active) "
                         "VALUES ('revision_unassigned','Unassigned','PROVINCE',true) RETURNING id"))

    def post(area, token=resident):
        return api("/posts", 201, "POST", {"areaId": area, "title": "Review in area",
                   "content": "Pending by area", "postType": "DISCUSSION",
                   "observedAt": datetime.now(timezone.utc).isoformat()}, token)["id"]

    local_post, outside_post, fallback_post, own_post = post(ward), post(outside), post(unassigned), post(ward, second)
    api("/moderation/queue", 401)
    api("/moderation/queue", 403, token=resident)
    api("/admin/moderation/queue", 403, token=second)
    queue = api("/moderation/queue", token=second)["items"]
    assert [item["id"] for item in queue] == [local_post, own_post]
    assert all(item["areaId"] == ward for item in queue)
    fallback_queue = api("/admin/moderation/queue?unassigned=true", token=admin)["items"]
    assert [item["id"] for item in fallback_queue] == [fallback_post]
    api(f"/moderation/posts/{outside_post}/approve", 404, "POST", token=second)
    api(f"/moderation/posts/{own_post}/approve", 403, "POST", token=second)
    api(f"/moderation/posts/{local_post}/reject", 400, "POST", token=second)
    api(f"/posts/{local_post}", 404)

    image = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aE0sAAAAASUVORK5CYII=")
    boundary = "FloodAIRevision3Image"
    upload = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"sample.png\"\r\n"
              "Content-Type: image/png\r\n\r\n").encode() + image + f"\r\n--{boundary}--\r\n".encode()
    media_ids = [
        api(f"/posts/{item}/media", 201, "POST", upload, resident,
            content_type=f"multipart/form-data; boundary={boundary}")["id"]
        for item in (local_post, outside_post)
    ]
    api(f"/posts/{local_post}/media/{media_ids[0]}", 404, token=second)
    assert api(f"/moderation/posts/{local_post}/media/{media_ids[0]}", token=second) == image
    api(f"/moderation/posts/{outside_post}/media/{media_ids[1]}", 404, token=second)
    api(f"/moderation/posts/{local_post}/media/{media_ids[1]}", 404, token=second)

    with ThreadPoolExecutor(max_workers=2) as pool:
        requests = [pool.submit(api, f"/moderation/posts/{local_post}/approve", (204, 409), "POST", token=token)
                    for token in (first, second)]
        results = [request.result() for request in requests]
    assert sum(result is None for result in results) == 1
    assert [result["status"] for result in results if result] == [409]
    assert sql(f"SELECT count(*) FROM moderation_actions WHERE post_id={local_post}") == "1"
    assert api(f"/posts/{local_post}")["moderationStatus"] == "APPROVED"

    api(f"/admin/posts/{outside_post}/approve", 204, "POST", token=admin)
    local_comment = api(f"/posts/{local_post}/comments", 201, "POST", {"content": "Open comment"}, resident)
    outside_comment = api(f"/posts/{outside_post}/comments", 201, "POST", {"content": "Outside"}, resident)
    assert local_comment["moderationStatus"] == "APPROVED"
    local_comment_id, outside_comment_id = local_comment["id"], outside_comment["id"]
    local_report = api("/content-reports", 201, "POST",
                       {"commentId": local_comment_id, "reason": "Review this comment"}, first)["id"]
    outside_report = api("/content-reports", 201, "POST",
                         {"commentId": outside_comment_id, "reason": "Outside report"}, first)["id"]
    own_report = api("/content-reports", 201, "POST",
                     {"postId": local_post, "reason": "My own report"}, second)["id"]
    reports = api("/moderation/reports", token=second)["items"]
    assert {report["id"] for report in reports} == {local_report, own_report}
    resolution = {"resolution": "RESOLVED", "reason": "Reviewed"}
    api(f"/moderation/reports/{outside_report}/resolve", 404, "POST", resolution, second)
    api(f"/moderation/reports/{own_report}/resolve", 403, "POST", resolution, second)
    api(f"/moderation/posts/{local_post}/hide", 403, "POST", {"reason": "Own report"}, second)
    api(f"/moderation/comments/{local_comment_id}/hide", 403, "POST", {"reason": "Own report"}, first)
    api(f"/moderation/reports/{local_report}/resolve", 204, "POST", resolution, second)
    api(f"/moderation/reports/{local_report}/resolve", 409, "POST", resolution, second)
    assert api(f"/posts/{local_post}/comments")["items"][0]["id"] == local_comment_id
    api(f"/moderation/comments/{outside_comment_id}/hide", 404, "POST", {"reason": "Outside"}, second)
    api(f"/moderation/comments/{local_comment_id}/hide", 204, "POST", {"reason": "Test hide"}, second)
    assert api(f"/posts/{local_post}/comments")["items"] == []
    api(f"/comments/{local_comment_id}", 204, "PATCH", {"content": "Edited for review"}, resident)
    assert [item["id"] for item in api("/moderation/queue?kind=comment", token=second)["items"]] == [local_comment_id]
    api(f"/moderation/comments/{local_comment_id}/approve", 204, "POST", token=second)

    api(f"/posts/{local_post}", 200, "PATCH", {"areaId": outside}, resident)
    api(f"/moderation/posts/{local_post}/approve", 404, "POST", token=second)
    api(f"/moderation/posts/{local_post}/media/{media_ids[0]}", 404, token=second)
    assert local_post in {item["id"] for item in api("/moderation/queue", token=first)["items"]}
    api(f"/admin/posts/{fallback_post}/approve", 204, "POST", token=admin)

    second_id = int(sql("SELECT id FROM users WHERE email='other@example.test'"))
    api(f"/admin/areas/{province}/moderators/{second_id}", 204, "DELETE", token=admin)
    api("/moderation/queue", 403, token=second)
    api(f"/moderation/posts/{own_post}/approve", 403, "POST", token=second)
    api(f"/moderation/comments/{local_comment_id}/hide", 403, "POST", {"reason": "Revoked"}, second)


def exercise_admin_users(base):
    def api(path, *args, **kwargs):
        return call(base, "/api/v1" + path, *args, **kwargs)

    def login(name, expected=200):
        return api("/auth/login", expected, "POST",
                   {"email": f"{name}@example.test", "password": "local revision3 smoke test password"})

    admin = login("admin")
    moderator = login("author")
    resident = login("resident")
    admin_token = admin["accessToken"]
    user_id = resident["user"]["id"]
    target = f"/admin/users/{user_id}"
    api("/admin/users", 401)
    api("/admin/users", 403, token=resident["accessToken"])
    api("/admin/users", 403, token=moderator["accessToken"])
    api(target, 403, token=moderator["accessToken"])
    api("/admin/users/999999", 404, token=admin_token)

    api("/auth/register", 201, "POST", {"email": "literal@example.test",
        "password": "local revision3 smoke test password", "displayName": "Literal 100%_\\"})
    def users(**query):
        path = "/admin/users" + ("?" + urlencode(query) if query else "")
        return api(path, token=admin_token)

    first, second = users(pageSize=2), users(page=2, pageSize=2)
    assert first["page"] == 1 and first["pageSize"] == 2 and first["hasNextPage"]
    assert second["page"] == 2 and len(second["items"]) == 2
    combined = first["items"] + second["items"]
    assert len({item["id"] for item in combined}) == 4
    assert [item["id"] for item in combined] == sorted((item["id"] for item in combined), reverse=True)
    assert users(page=99, pageSize=2)["items"] == []
    assert users(role="admin", status="active")["items"] == [admin["user"]]
    assert users(search="RESID", role="USER")["items"] == [resident["user"]]
    assert users(search="rEsIdEnT@")["items"] == [resident["user"]]
    for term in ("%", "_", "\\"):
        assert [item["email"] for item in users(search=term)["items"]] == ["literal@example.test"]
    for query in ("role=moderator", "status=disabled", "page=0", "pageSize=51"):
        api("/admin/users?" + query, 400, token=admin_token)

    fields = {"id", "email", "displayName", "role", "status", "createdAt"}
    assert set(api(target, token=admin_token)) == fields
    assert all(set(item) == fields for item in combined)
    api(target + "/status", 403, "PATCH", {"locked": True}, moderator["accessToken"])
    api(f"/admin/users/{admin['user']['id']}/status", 404, "PATCH", {"locked": True}, admin_token)
    locked = api(target + "/status", 200, "PATCH", {"locked": True}, admin_token)
    assert locked["status"] == "LOCKED"
    assert users(role="USER", status="LOCKED")["items"] == [locked]
    assert api(target, token=admin_token) == locked
    api("/me", 401, token=resident["accessToken"])
    login("resident", 401)
    unlocked = api(target + "/status", 200, "PATCH", {"locked": False}, admin_token)
    assert unlocked["status"] == "ACTIVE" and users(status="LOCKED")["items"] == []
    api("/me", 401, token=resident["accessToken"])
    assert login("resident")["user"] == unlocked


def exercise_weather_simulation(working, sql):
    sql("""
        INSERT INTO areas (code, name, level, is_active, weather_latitude, weather_longitude)
        VALUES ('hai_phong', 'Hai Phong', 'PROVINCE', true, 20.85, 106.68),
               ('da_nang', 'Da Nang', 'PROVINCE', true, NULL, NULL),
               ('ha_noi', 'Ha Noi', 'PROVINCE', true, 21.03, 105.85),
               ('dak_lak', 'Dak Lak', 'PROVINCE', true, NULL, NULL),
               ('hue', 'Hue', 'PROVINCE', true, NULL, NULL)
        """)
    areas = json.loads(sql("""
        SELECT json_object_agg(code, id) FROM areas
        WHERE code IN ('hai_phong', 'da_nang', 'ha_noi', 'dak_lak', 'hue')
        """))
    registry = json.loads(REGISTRY.read_text(encoding="utf-8-sig"))
    grids = {location["code"]: location["grid"] for location in registry["locations"]}
    expected = {
        "hai_phong": (20.85, 106.68),
        "da_nang": (grids["nong_son"]["latitude"], grids["nong_son"]["longitude"]),
        "ha_noi": (21.03, 105.85),
        "dak_lak": (grids["cung_son"]["latitude"], grids["cung_son"]["longitude"]),
    }
    other_id = int(sql("""
        INSERT INTO areas (code, name, level, is_active, weather_latitude, weather_longitude)
        VALUES ('weather_control', 'Weather control', 'PROVINCE', true, 20.85, 106.68) RETURNING id
        """))
    def weather_path(endpoint, area_id):
        return f"/api/v1/weather/{endpoint}?areaId={area_id}"

    def weather_choices(base):
        return {area["code"]: area for area in call(base, "/api/v1/areas?hasWeatherLocation=true")}

    def rainy_amounts(forecast):
        return tuple(hour["precipitationMm"] for hour in forecast["hourly"] if hour["precipitationMm"] > 0)

    # Keep a loopback port bound without listening so a real-provider attempt fails locally.
    with socket.socket() as unavailable:
        unavailable.bind(("127.0.0.1", 0))
        weather_url = f"http://127.0.0.1:{unavailable.getsockname()[1]}/"
        config = {
            "Weather__BaseUrl": weather_url,
            "Weather__Simulation__HaiPhongHeavyRain": "true",
            "Weather__Simulation__ForecastAreasHeavyRain": "true",
        }
        with patch.dict(os.environ, config):
            profiles = {}
            with app(DLL, working, "weather-simulated", weather_url) as base:
                choices = weather_choices(base)
                assert set(choices) == set(expected) | {"weather_control"}
                community_areas = {area["code"]: area for area in call(base, "/api/v1/areas")}
                assert community_areas["da_nang"]["weatherLatitude"] is None
                assert community_areas["dak_lak"]["weatherLongitude"] is None

                for code, coordinates in expected.items():
                    area_id = areas[code]
                    assert choices[code]["id"] == area_id
                    assert (choices[code]["weatherLatitude"], choices[code]["weatherLongitude"]) == coordinates
                    result = call(base, weather_path("forecast", area_id))
                    assert result["dataOrigin"] == "SIMULATED" and not result["isStale"]
                    assert result["areaId"] == area_id and result["sourceUrl"] == ""
                    assert (result["latitude"], result["longitude"]) == coordinates
                    assert len(result["hourly"]) == 168 and len(result["daily"]) == 7
                    rainy_hours = [hour for hour in result["hourly"] if hour["precipitationMm"] > 0]
                    assert [hour["validAt"][11:16] for hour in rainy_hours] == ["14:00", "15:00", "16:00", "17:00"]
                    amounts = rainy_amounts(result)
                    limits = [(20, 35), (30, 50), (30, 50), (20, 35)]
                    assert all(low <= mm <= high for mm, (low, high) in zip(amounts, limits, strict=True))
                    profiles[code] = amounts
                    assert rainy_amounts(call(base, weather_path("forecast", area_id))) == amounts
                    rain_day = rainy_hours[0]["validAt"][:10]
                    fetched = datetime.fromisoformat(result["fetchedAt"]).astimezone(timezone(timedelta(hours=7)))
                    expected_day = fetched.date() + timedelta(days=int(fetched.hour >= 17))
                    assert rain_day == expected_day.isoformat()
                    daily_rain = [(day["date"], day["precipitationMm"]) for day in result["daily"]
                                  if day["precipitationMm"] > 0]
                    assert daily_rain == [(rain_day, sum(amounts))]
                    assert 100 <= sum(amounts) <= 170

                    snapshot = call(base, weather_path("current", area_id))
                    assert snapshot["dataOrigin"] == "SIMULATED" and snapshot["intervalSeconds"] == 900
                    assert snapshot["areaId"] == area_id
                    assert (snapshot["latitude"], snapshot["longitude"]) == coordinates
                    valid_at = datetime.fromisoformat(snapshot["validAt"])
                    assert valid_at.utcoffset() == timedelta(hours=7) and valid_at.minute % 15 == 0
                    rain_hour = (valid_at - timedelta(microseconds=1)).hour + 1
                    expected_current = dict(zip(range(14, 18), amounts, strict=True)).get(rain_hour, 0) / 4
                    assert snapshot["precipitationMm"] == expected_current

                assert len(set(profiles.values())) > 1
                call(base, weather_path("forecast", other_id), 503)
                call(base, weather_path("forecast", 999999), 404)
                call(base, weather_path("forecast", areas["hue"]), 422)

            with app(DLL, working, "weather-production", weather_url, environment="Production") as base:
                assert set(weather_choices(base)) == {"hai_phong", "ha_noi", "weather_control"}
                call(base, weather_path("forecast", areas["hai_phong"]), 503)
                call(base, weather_path("forecast", areas["ha_noi"]), 503)
                call(base, weather_path("forecast", areas["da_nang"]), 422)
                call(base, weather_path("forecast", areas["dak_lak"]), 422)

            os.environ["Weather__Simulation__ForecastAreasHeavyRain"] = "false"
            with app(DLL, working, "weather-hai-phong-only", weather_url) as base:
                assert set(weather_choices(base)) == {"hai_phong", "ha_noi", "weather_control"}
                assert call(base, weather_path("forecast", areas["hai_phong"]))["dataOrigin"] == "SIMULATED"
                call(base, weather_path("forecast", areas["ha_noi"]), 503)
                call(base, weather_path("forecast", areas["da_nang"]), 422)

            os.environ["Weather__Simulation__HaiPhongHeavyRain"] = "false"
            os.environ["Weather__Simulation__ForecastAreasHeavyRain"] = "true"
            with app(DLL, working, "weather-forecast-areas-only", weather_url) as base:
                assert set(weather_choices(base)) == set(expected) | {"weather_control"}
                call(base, weather_path("forecast", areas["hai_phong"]), 503)
                # Compare the set of per-area results across launches, allowing individual coincidences.
                new_profiles = {}
                for code in ("da_nang", "ha_noi", "dak_lak"):
                    forecast = call(base, weather_path("forecast", areas[code]))
                    assert forecast["dataOrigin"] == "SIMULATED"
                    new_profiles[code] = rainy_amounts(forecast)
                assert any(amounts != profiles[code] for code, amounts in new_profiles.items())


def main(ef, output):
    with tempfile.TemporaryDirectory(prefix="floodai-revision3-") as folder:
        working = Path(folder)
        db = working / "db"
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        run("initdb", "-D", str(db), "--auth=trust", "--username=postgres", "--encoding=UTF8", "--locale=C")
        run("pg_ctl", "start", "-D", str(db), "-l", str(working / "pg.log"),
            "-o", f"-p {port} -h 127.0.0.1", "-w")
        try:
            os.environ.update(ASPNETCORE_ENVIRONMENT="Production", DOTNET_ENVIRONMENT="Production",
                              ConnectionStrings__FloodAI=f"Host=127.0.0.1;Port={port};Database=postgres;Username=postgres",
                              FlowForecast__UseDatabaseRegistry="true", CommunityMedia__RootPath=str(working / "media"),
                              Auth__DataProtectionKeysPath=str(working / "keys"))

            def sql(statement):
                return run("psql", "-XqAt", "-w", "-h", "127.0.0.1", "-p", str(port),
                           "-U", "postgres", "-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", statement)

            def migrate(target):
                run("dotnet", str(ef), "database", "update", target, "--no-build",
                    "--project", "FloodAI.DataAccess", "--startup-project", "FloodAI.Api")

            migrate(PRIOR)
            sql("INSERT INTO areas (code,name,level,is_active) VALUES ('revision','Revision','PROVINCE',true)")
            before = sql("SELECT row_to_json(areas)::text FROM areas WHERE code='revision'")
            migrate(CURRENT)
            assert sql("SELECT count(*) FROM \"__EFMigrationsHistory\"") == "7"
            assert sql("SELECT row_to_json(areas)::text FROM areas WHERE code='revision'") == before
            assert sql("SELECT jsonb_array_length(document->'locations') FROM forecast_registry_documents") == "7"
            assert sql("SELECT count(*) FROM pg_class WHERE relrowsecurity AND relname IN "
                       "('forecast_registry_documents','user_forecast_follows')") == "2"

            config = json.loads(REGISTRY.read_text(encoding="utf-8-sig"))
            config["locations"][0]["gridVerificationStatus"] = "UNVERIFIED"
            invalid = working / "invalid.json"
            invalid.write_text(json.dumps(config), encoding="utf-8")
            run("dotnet", str(DLL), "--publish-forecast-registry", str(invalid), expected=1)
            assert sql("SELECT document->'locations'->0->>'gridVerificationStatus' "
                       "FROM forecast_registry_documents") == "VERIFIED"

            config["locations"][0]["gridVerificationStatus"] = "VERIFIED"
            config["locations"][0]["capabilities"] = ["GLOFAS_DIRECT", "XGBOOST_RESEARCH"]
            published = working / "published.json"
            published.write_text(json.dumps(config), encoding="utf-8")
            run("dotnet", str(DLL), "--publish-forecast-registry", str(published))
            timestamp = sql("SELECT published_at FROM forecast_registry_documents")
            run("dotnet", str(DLL), "--publish-forecast-registry", str(published))
            assert sql("SELECT published_at FROM forecast_registry_documents") == timestamp
            migrate(ASSIGNMENTS)
            assert sql("SELECT relrowsecurity FROM pg_class WHERE relname='area_moderator_assignments'") == "t"
            registry_before = sql("SELECT document::text FROM forecast_registry_documents WHERE registry_key='public'")
            migrate(REMOVAL)
            assert sql("SELECT count(*) FROM \"__EFMigrationsHistory\"") == "9"
            assert sql("SELECT document::text FROM forecast_registry_documents WHERE registry_key='public'") == registry_before
            for table in LEGACY_TABLES:
                assert sql(f"SELECT to_regclass('public.{table}') IS NULL") == "t"
            with app(DLL, working, "revision3", "https://flood-api.open-meteo.com/") as base:
                details = call(base, "/api/v1/forecast-locations/nong_son")
                assert details["capabilities"] == ["GLOFAS_DIRECT", "XGBOOST_RESEARCH"]
                operation_count = exercise_http(base, sql, output)
                exercise_assignments(base, sql)
                try:
                    exercise_scoped_moderation(base, sql)
                    exercise_admin_users(base)
                except AssertionError:
                    log = (working / "revision3.log").read_text(encoding="utf-8", errors="replace")
                    print("\n".join(log.splitlines()[-65:]))
                    raise
            exercise_weather_simulation(working, sql)
            migrate(ASSIGNMENTS)
            for table in LEGACY_TABLES:
                assert sql(f"SELECT count(*) FROM public.{table}") == "0"
            migrate(CURRENT)
            assert sql("SELECT to_regclass('area_moderator_assignments') IS NULL") == "t"
            migrate(PRIOR)
            assert sql("SELECT to_regclass('forecast_registry_documents') IS NULL") == "t"
            assert sql("SELECT to_regclass('user_forecast_follows') IS NULL") == "t"
            assert sql("SELECT row_to_json(areas)::text FROM areas WHERE code='revision'") == before
            assert sql("SELECT count(*) FROM post_comments WHERE moderation_status='APPROVED'") == "3"
            migrate(CURRENT)
            assert sql("SELECT jsonb_array_length(document->'locations') FROM forecast_registry_documents") == "7"
            migrate(ASSIGNMENTS)
            assert sql("SELECT count(*) FROM area_moderator_assignments") == "0"
            migrate(REMOVAL)
            assert sql("SELECT to_regclass('public.observations') IS NULL") == "t"
            print(f"Passed: PostgreSQL upgrade/rollback/reapply, DB publication, OpenAPI compatibility "
                  f"({operation_count} operations), HTTP authorization, follows, scoped moderation, admin users and simulated weather.")
        finally:
            run("pg_ctl", "stop", "-D", str(db), "-m", "fast", "-w")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ef-dll", type=Path, required=True)
    parser.add_argument("--openapi-output", type=Path, required=True)
    args = parser.parse_args()
    main(args.ef_dll.resolve(), args.openapi_output.resolve())
