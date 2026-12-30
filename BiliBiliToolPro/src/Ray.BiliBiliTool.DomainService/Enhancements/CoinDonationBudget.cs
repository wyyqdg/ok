using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public sealed class CoinDonationBudget
{
    private static readonly ConcurrentDictionary<string, byte> ActiveAccounts = new();
    public int Remaining { get; private set; } = 5;

    public static async Task ExecuteAsync(BiliCookie cookie, IArticleDomainService? articles,
        IDonateCoinDomainService videos, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var userId = cookie.UserId;
        if (!ActiveAccounts.TryAdd(userId, 0))
            throw new BiliBusinessException("该账号正在执行投币，请勿同时补做");
        try
        {
            var budget = new CoinDonationBudget();
            if (articles is not null)
            {
                try
                {
                    if (await articles.AddCoinForArticles(cookie, budget, cancellationToken))
                        return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    TaskStepAccumulator.Record("专栏投币", TaskStepStatus.Failed,
                        TaskStepAccumulator.DescribeException(exception));
                    logger.LogWarning("专栏投币未完成（{reason}），保留失败记录", exception.GetType().Name);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (budget.Remaining > 0)
                await videos.AddCoinsForVideos(cookie, budget, cancellationToken);
        }
        finally { ActiveAccounts.TryRemove(userId, out _); }
    }

    internal async Task<int> RefreshAsync(DailyTaskOptions options, ICoinDomainService coins,
        BiliCookie cookie, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int target = Math.Clamp(options.NumberOfCoins, 0, 5);
        if (target == 0 || Remaining == 0)
            return Skip("目标数量为零或已完成");
        int donated;
        try { donated = await coins.GetDonatedCoins(cookie).WaitAsync(cancellationToken); }
        catch (InvalidOperationException) { return Unknown(logger, "获取今日已投币数失败"); }
        if (donated < 0) throw new BiliBusinessException("今日已投数量无效，未继续投币");
        if (donated >= target) return Skip("今日投币目标已完成");
        cancellationToken.ThrowIfCancellationRequested();
        decimal balance;
        try { balance = await coins.GetCoinBalance(cookie).WaitAsync(cancellationToken); }
        catch (InvalidOperationException) { return Unknown(logger, "获取硬币余额失败"); }
        var available = Math.Max(0m, decimal.Floor(balance) - Math.Max(0, options.NumberOfProtectedCoins));
        Remaining = (int)Math.Min(Math.Min(Remaining, target - donated), available);
        logger.LogInformation("【投币】目标 {target}，已投 {donated}，余额 {balance}，本轮最多 {remaining}",
            target, donated, balance, Remaining);
        return Remaining > 0 ? Remaining : Skip("扣除保留值后可用硬币不足一枚");
    }

    internal void Confirm() => Remaining = Math.Max(0, Remaining - 1);
    internal void Stop() => Remaining = 0;

    private int Unknown(ILogger logger, string reason)
    {
        Stop();
        logger.LogWarning("{reason}，跳过本次投币", reason);
        TaskStepAccumulator.Record("投币", TaskStepStatus.Failed, reason);
        return 0;
    }

    private int Skip(string reason)
    {
        Stop();
        TaskStepAccumulator.Record("投币", TaskStepStatus.Skipped, reason);
        return 0;
    }
}
