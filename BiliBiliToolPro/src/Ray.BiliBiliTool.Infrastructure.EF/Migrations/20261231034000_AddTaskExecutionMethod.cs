using Microsoft.EntityFrameworkCore.Migrations;

namespace Ray.BiliBiliTool.Web.Migrations;

public partial class AddTaskExecutionMethod : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ExecutionMethod",
            table: "bili_task_records",
            type: "INTEGER",
            nullable: true
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ExecutionMethod", table: "bili_task_records");
    }
}
