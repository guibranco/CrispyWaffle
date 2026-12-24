using System;
using System.Diagnostics;
using System.Threading;
using CrispyWaffle.Log;
using ThreadState = System.Threading.ThreadState;

namespace CrispyWaffle.Scheduler;

/// <summary>
/// Represents a job runner that manages the execution of a job based on a specified schedule.
/// This class checks if the current time matches the scheduled cron expression and executes the associated action in a separate thread.
/// Exceptions thrown by the action are passed to <see cref="LogConsumer.Handle(Exception)"/> and do not terminate the process.
/// Implements the <see cref="IJobRunner"/> interface.
/// </summary>
/// <seealso cref="IJobRunner"/>
public class JobRunner : IJobRunner
{
    /// <summary>
    /// The synchronization object used to ensure thread safety when executing jobs.
    /// </summary>
    private readonly object _syncRoot = new();

    /// <summary>
    /// The scheduler responsible for determining when the job should be executed based on a cron expression.
    /// </summary>
    private readonly IScheduler _scheduler;

    /// <summary>
    /// The action to be executed when the job is triggered.
    /// </summary>
    private readonly ThreadStart _threadStart;

    /// <summary>
    /// The thread that runs the job.
    /// </summary>
    private Thread _thread;

    /// <summary>
    /// Initializes a new instance of the <see cref="JobRunner"/> class.
    /// This constructor creates a job runner with a specified cron schedule and action to execute.
    /// </summary>
    /// <param name="schedule">A string representing the cron schedule for the job. It defines the times when the job should be executed.</param>
    /// <param name="threadStart">The action to execute when the job is triggered. It is represented as a <see cref="ThreadStart"/> delegate.</param>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="schedule"/> is null or whitespace, or if the <paramref name="threadStart"/> is null.</exception>
    public JobRunner(string schedule, ThreadStart threadStart)
    {
        if (string.IsNullOrWhiteSpace(schedule))
        {
            throw new ArgumentNullException(nameof(schedule), "Schedule cannot be null or empty.");
        }

        _scheduler = new CronScheduler(schedule);
        _threadStart = threadStart
            ?? throw new ArgumentNullException(nameof(threadStart), "ThreadStart cannot be null.");
        _thread = new Thread(RunJob);
    }

    /// <summary>
    /// Executes the job if the current time matches the schedule.
    /// This method checks whether the job is already running or waiting, and only starts a new thread if the job is not already being executed.
    /// </summary>
    /// <param name="dateTime">The current date and time. The job will be executed only if the time matches the cron schedule.</param>
    private void ExecuteInternal(DateTime dateTime)
    {
        var status = _thread.ThreadState;

        // Check if the job should be executed based on the cron schedule
        if (!_scheduler.IsTime(dateTime))
        {
            return;
        }

        // If the job is already running or waiting, do not start it again
        if (status == ThreadState.Running || status == ThreadState.WaitSleepJoin)
        {
            return;
        }

        // Start a new thread to execute the job
        _thread = new Thread(RunJob);
        _thread.Start();
    }

    /// <summary>
    /// Runs the job action and handles any exception it throws.
    /// An exception that leaves a thread's entry point terminates the process, so nothing may escape from this method.
    /// </summary>
    private void RunJob()
    {
        try
        {
            _threadStart();
        }
        catch (Exception exception)
        {
            HandleException(exception);
        }
    }

    /// <summary>
    /// Passes a job exception to the configured exception handler.
    /// If the handler itself fails, both exceptions are written to <see cref="System.Diagnostics.Trace"/>.
    /// </summary>
    /// <param name="exception">The exception thrown by the job action.</param>
    private static void HandleException(Exception exception)
    {
        try
        {
            LogConsumer.Handle(exception);
        }
        catch (Exception handlerException)
        {
            try
            {
                Trace.TraceError(
                    "Scheduled job failed: {0}. The exception handler also failed: {1}",
                    exception,
                    handlerException
                );
            }
            catch (Exception)
            {
                // A trace listener failed too. There is nowhere left to report to, and rethrowing would terminate the process.
            }
        }
    }

    /// <summary>
    /// Executes the job if the current time matches the schedule. This method ensures thread safety by locking the execution.
    /// </summary>
    /// <param name="dateTime">The current date and time. The job will be executed only if the time matches the cron schedule.</param>
    public void Execute(DateTime dateTime)
    {
        lock (_syncRoot)
        {
            ExecuteInternal(dateTime);
        }
    }
}
