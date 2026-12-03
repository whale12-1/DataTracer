using System;
using System.IO;
using DataTrace.Core.Rules;
using DataTrace.Core.Storage;
using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DataTrace.Tests
{
    public class DatabaseManagerTests
    {
        private static string CreateTempDbPath() =>
            Path.Combine(Path.GetTempPath(), $"datatrace-tests-{Guid.NewGuid():N}.db");

        private static void DeleteTempDb(string dbPath)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var file = dbPath + suffix;
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                }
                catch (IOException)
                {
                    // SQLite может ещё держать файл - не мешаем тесту завершиться
                }
            }
        }

        [Fact]
        public void Should_RoundTrip_Alert_Pid_And_Timestamp()
        {
            // Arrange
            string dbPath = CreateTempDbPath();
            try
            {
                var db = new DatabaseManager(dbPath);
                db.Initialize();

                var timestamp = new DateTime(2026, 1, 2, 3, 4, 5, 600, DateTimeKind.Utc);

                // Act - сохраняем алерт с PID и конкретным временем
                db.InsertAlert(new SecurityAlert
                {
                    RuleId = "TEST-001",
                    Severity = "High",
                    Description = "Проверка маппинга PID и времени",
                    Pid = 4242,
                    ProcessName = "testproc.exe",
                    RemoteDomain = "example.org",
                    Evidence = "evidence",
                    Timestamp = timestamp
                });

                var alerts = db.GetAlerts();

                // Assert - Pid и точное время вернулись из БД, а не "сейчас"
                var alert = Assert.Single(alerts);
                Assert.Equal("TEST-001", alert.RuleId);
                Assert.Equal(4242u, alert.Pid);
                Assert.Equal(timestamp, alert.Timestamp);
                Assert.Equal(DateTimeKind.Utc, alert.Timestamp.Kind);
                Assert.True(alert.Timestamp < DateTime.UtcNow, "Timestamp не должен подменяться текущим временем");
            }
            finally
            {
                DeleteTempDb(dbPath);
            }
        }

        [Fact]
        public void Should_Migrate_Legacy_Alerts_Table_And_Return_Zero_Pid()
        {
            // Arrange - база со старой схемой (без колонки Pid)
            string dbPath = CreateTempDbPath();
            try
            {
                long storedMillis = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)
                    .ToUnixTimeMilliseconds();

                using (var connection = new SqliteConnection($"Data Source={dbPath}"))
                {
                    connection.Open();
                    connection.Execute(@"
                        CREATE TABLE Alerts (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            RuleId TEXT,
                            Severity TEXT,
                            Description TEXT,
                            ProcessName TEXT,
                            RemoteDomain TEXT,
                            Evidence TEXT,
                            TimestampUtc INTEGER
                        );");
                    connection.Execute(
                        @"INSERT INTO Alerts (RuleId, Severity, Description, ProcessName, RemoteDomain, Evidence, TimestampUtc)
                          VALUES ('DLP-001', 'Critical', 'legacy', 'Clipboard', 'LocalHost', 'AKIA...', @TimestampUtc);",
                        new { TimestampUtc = storedMillis });
                }

                // Act - Initialize должен добавить колонку Pid, GetAlerts - прочитать время
                var db = new DatabaseManager(dbPath);
                db.Initialize();
                var alerts = db.GetAlerts();

                // Assert
                var alert = Assert.Single(alerts);
                Assert.Equal(0u, alert.Pid);
                Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(storedMillis).UtcDateTime, alert.Timestamp);
            }
            finally
            {
                DeleteTempDb(dbPath);
            }
        }
    }
}
