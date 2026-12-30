using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.EF;

namespace BlazingQuartz.Core.History
{
    public class ExecutionLogStore : IExecutionLogStore
    {
        private readonly ILogger<ExecutionLogStore> _logger;
        private readonly BiliDbContext _dbContext;

        public ExecutionLogStore(
            ILogger<ExecutionLogStore> logger,
            BiliDbContext dbContext,
            IExecutionLogRawSqlProvider sqlProvider
        )
        {
            _logger = logger;
            _dbContext = dbContext;
        }

        public async Task AddExecutionLog(ExecutionLog log, CancellationToken cancelToken = default)
        {
            await _dbContext.ExecutionLogs.AddAsync(log, cancelToken);
        }

        public bool Exists(ExecutionLog log)
        {
            return _dbContext.ExecutionLogs.Any(l => l.RunInstanceId == log.RunInstanceId);
        }

        public async Task<int> DeleteLogsByDays(
            int daysToKeep,
            CancellationToken cancelToken = default
        )
        {
            ArgumentOutOfRangeException.ThrowIfNegative(daysToKeep);
            var oldDate = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-daysToKeep - 1));
            return await _dbContext.ExecutionLogs
                .Where(log => log.DateAddedUtc < oldDate)
                .ExecuteDeleteAsync(cancelToken);
        }

        public async Task SaveChangesAsync(CancellationToken cancelToken = default)
        {
            await _dbContext.SaveChangesAsync(cancelToken);
        }

        public ValueTask UpdateExecutionLog(ExecutionLog log)
        {
            var entry = _dbContext
                .ExecutionLogs.Where(l => l.RunInstanceId == log.RunInstanceId)
                .FirstOrDefault();

            if (entry != null)
            {
                entry.ExecutionLogDetail = log.ExecutionLogDetail;
                entry.ErrorMessage = log.ErrorMessage;
                entry.ExecutionLogDetail = log.ExecutionLogDetail;
                entry.IsVetoed = log.IsVetoed;
                entry.JobRunTime = log.JobRunTime;
                entry.Result = log.Result;
                entry.IsException = log.IsException;
                entry.IsSuccess = log.IsSuccess;
                entry.ReturnCode = log.ReturnCode;

                _dbContext.ExecutionLogs.Update(entry);
            }
            else
            {
                _logger.LogWarning(
                    "Failed to UpdateExecutionLog. Cannot find run instance id [{runInstanceId}]",
                    log.RunInstanceId
                );
            }

            return ValueTask.CompletedTask;
        }

        public async Task MarkExecutingJobAsIncomplete(CancellationToken cancellToken = default)
        {
            var isSuccessNullJobs = _dbContext.ExecutionLogs.Where(l =>
                !l.IsSuccess.HasValue && l.LogType == LogType.ScheduleJob
            );

            foreach (var log in isSuccessNullJobs)
            {
                log.IsSuccess = false;
                log.ErrorMessage = "Incomplete execution.";
                log.JobRunTime = null;
            }

            await _dbContext.SaveChangesAsync(cancellToken);
        }
    }
}
