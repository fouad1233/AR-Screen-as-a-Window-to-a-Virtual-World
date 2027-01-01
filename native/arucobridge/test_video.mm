// Check of video.mm without a microphone: a white flash and a beep at the same moment, once per second.
//   clang++ -std=c++17 test_video.mm -framework AVFoundation -framework CoreMedia -framework CoreVideo -framework Foundation -o test_video
//   ./test_video out.mp4        in out.mp4 the beep must come soundDelay (100 ms) after the flash
//   ./test_video out2.mp4 mute  the sound stops after 1 s: no frame may be lost
#include "video.mm"
#include <cstring>
#include <unistd.h>
#include <vector>

static double Host() { return CMTimeGetSeconds(CMClockGetTime(CMClockGetHostTimeClock())); }
static bool Loud(double t) { return t > 0 && fmod(t, 1) >= 0.5 && fmod(t, 1) < 0.6; }

int main(int argc, char** argv)
{
    bool mute = argc > 2 && !strcmp(argv[2], "mute");
    const int W = 1280, H = 720;
    auto* v = (Video*)ab_video_open(argv[1], W, H, 0, 0.1);
    if (!v) { puts("can't open"); return 1; }
    double t0 = Host() + 0.5;  // first frame; the sound starts before it

    __block bool stop = false;
    dispatch_semaphore_t ended = dispatch_semaphore_create(0);
    dispatch_async(dispatch_get_global_queue(0, 0), ^{
        CMAudioFormatDescriptionRef format;
        AudioStreamBasicDescription d = {48000, kAudioFormatLinearPCM, kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, 4, 1, 4, 1, 32, 0};
        CMAudioFormatDescriptionCreate(nullptr, &d, 0, nullptr, 0, nullptr, nullptr, &format);
        for (double t = -0.4; !stop; t += 0.01)
        {
            while (Host() < t0 + t + 0.01) usleep(1000);
            if (mute && t > 1) continue;
            std::vector<float> s(480);
            for (int i = 0; i < 480; i++) s[i] = Loud(t + i / 48000.0) ? 0.5f * sinf(i * 2 * M_PI * 10 / 480) : 0;
            CMBlockBufferRef block; CMSampleBufferRef samples;
            CMBlockBufferCreateWithMemoryBlock(nullptr, nullptr, 1920, nullptr, nullptr, 0, 1920, kCMBlockBufferAssureMemoryNowFlag, &block);
            CMBlockBufferReplaceDataBytes(s.data(), block, 0, 1920);
            CMAudioSampleBufferCreateReadyWithPacketDescriptions(nullptr, block, format, 480, CMTimeMakeWithSeconds(t0 + t, 48000), nullptr, &samples);
            dispatch_sync(v->queue, ^{ AddSound(v, samples, t0 + t); });
            CFRelease(samples); CFRelease(block);
        }
        dispatch_semaphore_signal(ended);
    });

    std::vector<uint8_t> picture(W * H * 4);
    int skipped = 0;
    for (int i = 0; i < 240; i++)
    {
        double t = i / 30.0;
        while (Host() < t0 + t) usleep(500);
        memset(picture.data(), Loud(t + 1e-6) ? 255 : 0, picture.size());
        skipped += !ab_video_write(v, picture.data(), 0, t);
    }
    stop = true;
    dispatch_semaphore_wait(ended, DISPATCH_TIME_FOREVER);
    float peak;
    int frames = ab_video_close(v, &peak);
    printf("%d frames, %d skipped, peak %.2f\n", frames, skipped, peak);
    return frames != 240 || skipped || peak < 0.4f;
}
