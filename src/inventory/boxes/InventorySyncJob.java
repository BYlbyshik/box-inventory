package inventory.boxes;

import android.app.job.JobParameters;
import android.app.job.JobService;

public final class InventorySyncJob extends JobService {
    @Override public boolean onStartJob(JobParameters params) {
        SyncController.get(this).runJob(() -> jobFinished(params, false),
                retry -> jobFinished(params, retry && params.getJobId() == SyncController.SEND_JOB));
        return true;
    }

    @Override public boolean onStopJob(JobParameters params) {
        return params.getJobId() == SyncController.SEND_JOB;
    }
}
