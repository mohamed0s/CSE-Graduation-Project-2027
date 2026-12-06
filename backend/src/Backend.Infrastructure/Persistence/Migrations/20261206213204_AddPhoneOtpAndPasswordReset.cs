using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPhoneOtpAndPasswordReset : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM users WHERE phone_number IS NULL OR btrim(phone_number) = '') THEN
                        RAISE EXCEPTION 'Pre-migration audit required: users table contains NULL or blank phone_number rows.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM users WHERE phone_number !~ '^\+[1-9][0-9]{7,14}$') THEN
                        RAISE EXCEPTION 'Pre-migration audit required: users table contains non-E.164 phone_number rows.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM users GROUP BY phone_number HAVING COUNT(*) > 1) THEN
                        RAISE EXCEPTION 'Pre-migration audit required: users table contains duplicate phone_number rows.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM users WHERE email <> lower(btrim(email))) THEN
                        RAISE EXCEPTION 'Pre-migration audit required: users table contains unnormalized email rows.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM users WHERE status = 'ACTIVE') THEN
                        RAISE EXCEPTION 'Pre-migration remediation required: existing ACTIVE users lack phone_verified_at. Review and approve remediation before applying.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_status",
                table: "users");

            migrationBuilder.AlterColumn<string>(
                name: "status",
                table: "users",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "PENDING_VERIFICATION",
                oldClrType: typeof(string),
                oldType: "varchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "ACTIVE");

            migrationBuilder.AlterColumn<string>(
                name: "phone_number",
                table: "users",
                type: "varchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "varchar(30)",
                oldMaxLength: 30,
                oldNullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "phone_verified_at",
                table: "users",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "password_reset_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_password_reset_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_password_reset_tokens_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "phone_otps",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    phone_number = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    otp_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    resend_available_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    max_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 5),
                    delivery_failed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    invalidated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_phone_otps", x => x.id);
                    table.CheckConstraint("ck_phone_otps_attempts", "attempts >= 0 AND attempts <= max_attempts");
                    table.CheckConstraint("ck_phone_otps_expiry", "expires_at > created_at");
                    table.CheckConstraint("ck_phone_otps_state", "NOT (consumed_at IS NOT NULL AND invalidated_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_phone_otps_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "uq_users_phone_number",
                table: "users",
                column: "phone_number",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_email_normalized",
                table: "users",
                sql: "email = lower(btrim(email))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_phone_number_e164",
                table: "users",
                sql: "phone_number ~ '^\\+[1-9][0-9]{7,14}$'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_status",
                table: "users",
                sql: "status IN ('PENDING_VERIFICATION','ACTIVE','SUSPENDED','DELETED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_status_phone_verified",
                table: "users",
                sql: "(status = 'ACTIVE' AND phone_verified_at IS NOT NULL) OR (status = 'PENDING_VERIFICATION' AND phone_verified_at IS NULL) OR (status IN ('SUSPENDED','DELETED'))");

            migrationBuilder.CreateIndex(
                name: "ix_password_reset_tokens_user_id",
                table: "password_reset_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "uq_password_reset_tokens_token_hash",
                table: "password_reset_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_phone_otps_expires_at",
                table: "phone_otps",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_phone_otps_user_id_created_at",
                table: "phone_otps",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "uq_phone_otps_active_phone",
                table: "phone_otps",
                column: "phone_number",
                unique: true,
                filter: "consumed_at IS NULL AND invalidated_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "uq_phone_otps_active_user",
                table: "phone_otps",
                column: "user_id",
                unique: true,
                filter: "consumed_at IS NULL AND invalidated_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "password_reset_tokens");

            migrationBuilder.DropTable(
                name: "phone_otps");

            migrationBuilder.DropIndex(
                name: "uq_users_phone_number",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_email_normalized",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_phone_number_e164",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_status",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_status_phone_verified",
                table: "users");

            migrationBuilder.DropColumn(
                name: "phone_verified_at",
                table: "users");

            migrationBuilder.AlterColumn<string>(
                name: "status",
                table: "users",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "ACTIVE",
                oldClrType: typeof(string),
                oldType: "varchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "PENDING_VERIFICATION");

            migrationBuilder.AlterColumn<string>(
                name: "phone_number",
                table: "users",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(30)",
                oldMaxLength: 30);

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_status",
                table: "users",
                sql: "status IN ('ACTIVE','SUSPENDED','DELETED')");
        }
    }
}
