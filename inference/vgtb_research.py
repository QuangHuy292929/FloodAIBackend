"""Replay frozen Vu Gia–Thu Bon v2/v3 XGBoost artifacts locally."""

import argparse
import json
from pathlib import Path
import sys


def replay(args):
    sys.path.insert(0, str(args.ml_root.resolve()))
    import numpy as np
    import pandas as pd
    import xgboost as xgb
    from forecast import load
    from research_v2 import FEATURES, rain_features
    from sources import sha

    root = args.ml_root.resolve()
    grids = root / "data/grids.json"
    v2_run = root / "v2/run"
    v2 = load(v2_run / "registry.json")
    issue = pd.Timestamp(args.issue_date)
    if v2["grid_configuration_sha256"] != sha(grids):
        raise ValueError("Registered grid differs")
    spec = next((row for row in v2["station_horizons"] if row["station"] == args.station
                 and row["horizon_days"] == args.horizon), None)
    if spec is None:
        raise ValueError("Station or horizon not registered")

    def weather_frame(data):
        frame = pd.read_csv(data, parse_dates=["date_utc"])
        rows = frame.loc[frame.reference_location.eq(args.station)].set_index("date_utc").sort_index()
        if not rows.index.equals(pd.date_range(rows.index.min(), rows.index.max())):
            raise ValueError("Archived rows must be daily and consecutive")
        station_grid = load(grids)["grids"][args.station]["grid_id"]
        if not rows.grid_id.eq(station_grid).all() or issue not in rows.index:
            raise ValueError("Grid differs or issue date is outside the archived dataset")
        target = issue + pd.Timedelta(days=args.horizon)
        if target not in rows.index or pd.isna(rows.at[target, "river_discharge_m3s"]):
            raise ValueError("Target is outside the research replay dataset")
        return rows

    def require_complete(features, columns):
        if not np.isfinite(features[columns].to_numpy()).all():
            raise ValueError("Archive has incomplete forecast inputs at the requested date")

    if args.version == "v2":
        data = root / "v2/data/daily.csv.gz"
        if sha(data) != v2["historical_dataset_sha256"]:
            raise ValueError("Frozen v2 dataset differs")
        row = rain_features(weather_frame(data)).loc[[issue]]
        require_complete(row, FEATURES)
        selected = next(arm for arm in spec["candidates"] if arm["method"] == spec["selected_on_validation"])
        artifact = v2_run / "models" / selected["artifact"]
        if sha(artifact) != selected["sha256"]:
            raise ValueError("Frozen v2 artifact differs")
        model = xgb.XGBRegressor(n_jobs=4)
        model.load_model(artifact)
        if list(model.feature_names_in_) != FEATURES or model.best_iteration + 1 != selected["rounds_used"]:
            raise ValueError("v2 feature order or inference rounds differ")
        value = float(np.maximum(0, np.expm1(model.predict(row[FEATURES])))[0])
        outputs = [{"method": selected["method"], "dischargeM3s": value, "artifactSha256": selected["sha256"]}]
    else:
        from v3.study import FEATURES as V3_FEATURES, feature_frame, predictions
        bundle = root / "v3"
        run = bundle / "validation"
        registry = load(run / "registry.json")
        if (registry["grid_sha256"] != sha(grids)
                or registry["baseline_registry_sha256"] != sha(v2_run / "registry.json")
                or registry["features"]["ordered"] != V3_FEATURES):
            raise ValueError("v3 grid, baseline registry or feature schema differs")
        if args.horizon not in (1, 3):
            raise ValueError("Frozen v3 supports only D+1 and D+3")
        if issue.year == 2025:
            data = bundle / "dataset/holdout.csv.gz"
            audit = load(bundle / "holdout/audit.json")
            if sha(run / "registry.json") != audit["locked_registry_sha256"]:
                raise ValueError("Frozen v3 holdout registry differs")
            expected_hash = audit["holdout_sha256"]
        else:
            data = bundle / "dataset/development.csv.gz"
            expected_hash = registry["development_sha256"]
        if sha(data) != expected_hash:
            raise ValueError("Frozen v3 dataset differs")
        frozen = next(arm for arm in registry["station_horizons"] if arm["station"] == args.station
                      and arm["horizon_days"] == args.horizon)
        row = feature_frame(weather_frame(data)).loc[[issue]]
        require_complete(row, V3_FEATURES)
        amounts, scores = predictions(row, spec, frozen["models"], run / "models")
        outputs = []
        for name, arm in frozen["models"].items():
            result = {"method": name, "artifactSha256": arm["sha256"]}
            if name == "v3_classifier":
                result["classifierScore"] = float(scores[name][0])
            else:
                result["dischargeM3s"] = float(amounts[name][0])
            outputs.append(result)

    return {"mode":"RESEARCH", "modelVersion":args.version, "stationCode":args.station,
            "issueDateUtc":str(issue.date()), "targetDateUtc":str((issue+pd.Timedelta(days=args.horizon)).date()),
            "horizonDays":args.horizon, "outputs":outputs, "officialAlertLevel":None}


if __name__ == "__main__":
    from datetime import date

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ml-root",type=Path,default=Path(__file__).resolve().parents[2]/"ml/vgtb_flow")
    parser.add_argument("--version",choices=("v2","v3"),required=True)
    parser.add_argument("--station",choices=("nong_son","thanh_my"),required=True)
    parser.add_argument("--issue-date",type=date.fromisoformat,required=True)
    parser.add_argument("--horizon",type=int,choices=(1,3,7),required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args),allow_nan=False,indent=2))
    except ValueError as error:
        parser.error(str(error))

