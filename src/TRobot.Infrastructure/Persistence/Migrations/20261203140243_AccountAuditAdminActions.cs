using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TRobot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountAuditAdminActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountAudits_Action",
                table: "AccountAudits");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountAudits_Action",
                table: "AccountAudits",
                sql: "Action IN ('AdministratorInitialized', 'OrganizerCreated', 'PasswordChanged', 'EventGranted', 'EventRevoked', 'AccountEnabled', 'AccountDisabled', 'AdministratorGranted', 'AdministratorRevoked', 'PasswordReset')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountAudits_Action",
                table: "AccountAudits");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountAudits_Action",
                table: "AccountAudits",
                sql: "Action IN ('AdministratorInitialized', 'OrganizerCreated', 'PasswordChanged', 'EventGranted', 'EventRevoked', 'AccountEnabled', 'AccountDisabled')");
        }
    }
}
