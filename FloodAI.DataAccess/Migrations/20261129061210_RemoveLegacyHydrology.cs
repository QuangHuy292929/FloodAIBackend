using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FloodAI.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyHydrology : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "observations");

            migrationBuilder.DropTable(
                name: "warning_evaluations");

            migrationBuilder.DropTable(
                name: "forecast_values");

            migrationBuilder.DropTable(
                name: "station_thresholds");

            migrationBuilder.DropTable(
                name: "forecast_models");

            migrationBuilder.DropTable(
                name: "forecast_runs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "forecast_models",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    station_id = table.Column<long>(type: "bigint", nullable: false),
                    artifact_path = table.Column<string>(type: "text", nullable: false),
                    horizon_hours = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    manifest_hash = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_forecast_models", x => x.id);
                    table.ForeignKey(
                        name: "FK_forecast_models_stations_station_id",
                        column: x => x.station_id,
                        principalTable: "stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "forecast_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    station_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    input_hash = table.Column<string>(type: "text", nullable: false),
                    issue_time_local = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    model_bundle_hash = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_forecast_runs", x => x.id);
                    table.ForeignKey(
                        name: "FK_forecast_runs_stations_station_id",
                        column: x => x.station_id,
                        principalTable: "stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "observations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    metric_id = table.Column<long>(type: "bigint", nullable: false),
                    source_id = table.Column<long>(type: "bigint", nullable: false),
                    station_id = table.Column<long>(type: "bigint", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    data_origin = table.Column<string>(type: "text", nullable: false, defaultValue: "UNCLASSIFIED"),
                    ingested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    quality_status = table.Column<string>(type: "text", nullable: false),
                    timestamp_local = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    value_raw = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_observations", x => x.id);
                    table.CheckConstraint("ck_observations_data_origin", "data_origin IN ('OBSERVED', 'ESTIMATED', 'SYNTHETIC', 'UNCLASSIFIED')");
                    table.ForeignKey(
                        name: "FK_observations_data_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "data_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_observations_metrics_metric_id",
                        column: x => x.metric_id,
                        principalTable: "metrics",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_observations_stations_station_id",
                        column: x => x.station_id,
                        principalTable: "stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "station_thresholds",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    station_id = table.Column<long>(type: "bigint", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    threshold_type = table.Column<string>(type: "text", nullable: false),
                    unit_status = table.Column<string>(type: "text", nullable: false),
                    value_raw = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_station_thresholds", x => x.id);
                    table.ForeignKey(
                        name: "FK_station_thresholds_stations_station_id",
                        column: x => x.station_id,
                        principalTable: "stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "forecast_values",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    model_id = table.Column<long>(type: "bigint", nullable: false),
                    run_id = table.Column<long>(type: "bigint", nullable: false),
                    horizon_hours = table.Column<int>(type: "integer", nullable: false),
                    predicted_value_raw = table.Column<double>(type: "double precision", nullable: false),
                    target_time_local = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_forecast_values", x => x.id);
                    table.ForeignKey(
                        name: "FK_forecast_values_forecast_models_model_id",
                        column: x => x.model_id,
                        principalTable: "forecast_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_forecast_values_forecast_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "forecast_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "warning_evaluations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    forecast_value_id = table.Column<long>(type: "bigint", nullable: false),
                    threshold_id = table.Column<long>(type: "bigint", nullable: false),
                    evaluated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warning_evaluations", x => x.id);
                    table.ForeignKey(
                        name: "FK_warning_evaluations_forecast_values_forecast_value_id",
                        column: x => x.forecast_value_id,
                        principalTable: "forecast_values",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_warning_evaluations_station_thresholds_threshold_id",
                        column: x => x.threshold_id,
                        principalTable: "station_thresholds",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_forecast_models_station_id_version_horizon_hours",
                table: "forecast_models",
                columns: new[] { "station_id", "version", "horizon_hours" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_forecast_runs_station_id",
                table: "forecast_runs",
                column: "station_id");

            migrationBuilder.CreateIndex(
                name: "IX_forecast_values_model_id",
                table: "forecast_values",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "IX_forecast_values_run_id_horizon_hours",
                table: "forecast_values",
                columns: new[] { "run_id", "horizon_hours" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_observations_metric_id",
                table: "observations",
                column: "metric_id");

            migrationBuilder.CreateIndex(
                name: "IX_observations_source_id",
                table: "observations",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "IX_observations_station_id_metric_id_source_id_timestamp_local",
                table: "observations",
                columns: new[] { "station_id", "metric_id", "source_id", "timestamp_local" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_station_thresholds_station_id",
                table: "station_thresholds",
                column: "station_id");

            migrationBuilder.CreateIndex(
                name: "IX_warning_evaluations_forecast_value_id",
                table: "warning_evaluations",
                column: "forecast_value_id");

            migrationBuilder.CreateIndex(
                name: "IX_warning_evaluations_threshold_id",
                table: "warning_evaluations",
                column: "threshold_id");
        }
    }
}
