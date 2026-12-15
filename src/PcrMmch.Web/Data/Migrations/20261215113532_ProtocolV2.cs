using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProtocolV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "service_number",
                table: "users",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "unit",
                table: "users",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "receipt_created_at",
                table: "handovers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receipt_sha256",
                table: "handovers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receipt_storage_key",
                table: "handovers",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "duration_manual",
                table: "attachments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "duration_seconds",
                table: "attachments",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "note",
                table: "attachments",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "recorded_at",
                table: "attachments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recording_source",
                table: "attachments",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            // Potvrzení o převzetí: jakmile vznikne, jeho otisk a čas nelze změnit (soubor smí zmizet jen skartací).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION handovers_immutable() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'handovers: záznam o předání nelze smazat'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.id <> OLD.id OR NEW.case_id <> OLD.case_id OR NEW.sequence_number <> OLD.sequence_number
                       OR NEW.number <> OLD.number OR NEW.submitted_at <> OLD.submitted_at
                       OR NEW.submitted_by_id <> OLD.submitted_by_id OR NEW.protocol_sha256 <> OLD.protocol_sha256 THEN
                        RAISE EXCEPTION 'handovers: identifikační údaje předání nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF OLD.receipt_sha256 IS NOT NULL AND (NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256
                       OR NEW.receipt_created_at IS DISTINCT FROM OLD.receipt_created_at) THEN
                        RAISE EXCEPTION 'handovers: potvrzení o převzetí nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION handovers_immutable() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'handovers: záznam o předání nelze smazat'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.id <> OLD.id OR NEW.case_id <> OLD.case_id OR NEW.sequence_number <> OLD.sequence_number
                       OR NEW.number <> OLD.number OR NEW.submitted_at <> OLD.submitted_at
                       OR NEW.submitted_by_id <> OLD.submitted_by_id OR NEW.protocol_sha256 <> OLD.protocol_sha256 THEN
                        RAISE EXCEPTION 'handovers: identifikační údaje předání nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                """);

            migrationBuilder.DropColumn(
                name: "service_number",
                table: "users");

            migrationBuilder.DropColumn(
                name: "unit",
                table: "users");

            migrationBuilder.DropColumn(
                name: "receipt_created_at",
                table: "handovers");

            migrationBuilder.DropColumn(
                name: "receipt_sha256",
                table: "handovers");

            migrationBuilder.DropColumn(
                name: "receipt_storage_key",
                table: "handovers");

            migrationBuilder.DropColumn(
                name: "duration_manual",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "duration_seconds",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "note",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "recorded_at",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "recording_source",
                table: "attachments");
        }
    }
}
