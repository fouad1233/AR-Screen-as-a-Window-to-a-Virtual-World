// Writes frames into an .mp4 (H.264) with macOS's own encoder, with the sound of the default microphone (AAC).
// Every frame carries its real time, so the video plays at the right speed even if a frame is missing.
#import <AVFoundation/AVFoundation.h>
#include <atomic>
#include <cmath>
#include <cstdint>

namespace {
struct Video
{
    AVAssetWriter* writer;
    AVAssetWriterInput* input;
    AVAssetWriterInputPixelBufferAdaptor* adaptor;
    int width, height, frames = 0;
    double start = 0;

    // Sound. The microphone runs on its own queue and starts before the first frame.
    AVCaptureSession* session = nil;
    id microphone = nil;
    dispatch_queue_t queue = nullptr;
    AVAssetWriterInput* soundInput = nil;
    double soundDelay = 0;
    std::atomic<bool> heard{false};           // the microphone delivers samples
    std::atomic<double> startHost{-1};        // host clock time of the first frame, -1 before it
    float peak = -1;                          // loudest sample in the file (0..1), -1 = no sound in the file
};

NSDictionary* SoundFormat()
{
    return @{AVFormatIDKey: @(kAudioFormatLinearPCM), AVSampleRateKey: @48000, AVNumberOfChannelsKey: @1,
             AVLinearPCMBitDepthKey: @32, AVLinearPCMIsFloatKey: @YES, AVLinearPCMIsBigEndianKey: @NO, AVLinearPCMIsNonInterleaved: @NO};
}

// Adds microphone samples (mono float), recorded at `hostSeconds` on the host clock. Only on v->queue.
void AddSound(Video* v, CMSampleBufferRef samples, double hostSeconds)
{
    v->heard = true;
    double start = v->startHost;
    if (start < 0 || !v->soundInput || !v->soundInput.readyForMoreMediaData) return;
    double t = hostSeconds - start + v->soundDelay;
    if (t < 0) return;
    CMSampleTimingInfo timing = {CMTimeMake(1, 48000), CMTimeMakeWithSeconds(t, 48000), kCMTimeInvalid};
    CMSampleBufferRef moved = nullptr;
    if (CMSampleBufferCreateCopyWithNewTiming(nullptr, samples, 1, &timing, &moved) != noErr) return;
    if ([v->soundInput appendSampleBuffer:moved])
    {
        char* data = nullptr; size_t bytes = 0;
        if (CMBlockBufferRef block = CMSampleBufferGetDataBuffer(moved))
            if (CMBlockBufferGetDataPointer(block, 0, &bytes, nullptr, &data) == noErr)
                for (size_t i = 0; i < bytes / 4; i++) v->peak = fmaxf(v->peak, fabsf(((float*)data)[i]));
    }
    CFRelease(moved);
}
}

@interface ABMicrophone : NSObject <AVCaptureAudioDataOutputSampleBufferDelegate>
{ @public Video* video; }
@end
@implementation ABMicrophone
- (void)captureOutput:(AVCaptureOutput*)output didOutputSampleBuffer:(CMSampleBufferRef)samples fromConnection:(AVCaptureConnection*)connection
{
    CMTime t = CMSampleBufferGetPresentationTimeStamp(samples);
    if (CMClockRef clock = video->session.synchronizationClock) t = CMSyncConvertTime(t, clock, CMClockGetHostTimeClock());
    AddSound(video, samples, CMTimeGetSeconds(t));
}
@end

extern "C" {

// Microphone permission: 1 = allowed, 0 = not answered yet (asks the user), -1 = denied.
int ab_microphone_access()
{
    @autoreleasepool {
        AVAuthorizationStatus status = [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
        if (status == AVAuthorizationStatusNotDetermined)
        {
            [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL) {}];
            return 0;
        }
        return status == AVAuthorizationStatusAuthorized ? 1 : -1;
    }
}

// Prepares the file (an existing one is an error) and starts the microphone if sound = 1. Returns a handle, or null.
// Call it about a second before the first frame: the microphone needs a moment to start.
// soundDelay: seconds the sound is moved back, because the camera picture arrives late.
void* ab_video_open(const char* path, int width, int height, int sound, double soundDelay)
{
    @autoreleasepool {
        NSURL* url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:path]];
        if ([NSFileManager.defaultManager fileExistsAtPath:url.path]) return nullptr;
        AVAssetWriter* writer = [AVAssetWriter assetWriterWithURL:url fileType:AVFileTypeMPEG4 error:nil];
        if (!writer) return nullptr;
        AVAssetWriterInput* input = [AVAssetWriterInput assetWriterInputWithMediaType:AVMediaTypeVideo outputSettings:@{
            AVVideoCodecKey: AVVideoCodecTypeH264, AVVideoWidthKey: @(width), AVVideoHeightKey: @(height),
            AVVideoCompressionPropertiesKey: @{AVVideoAverageBitRateKey: @12000000}  // 12 Mbit/s: about 90 MB per minute
        }];
        input.expectsMediaDataInRealTime = YES;
        AVAssetWriterInputPixelBufferAdaptor* adaptor = [AVAssetWriterInputPixelBufferAdaptor
            assetWriterInputPixelBufferAdaptorWithAssetWriterInput:input
            sourcePixelBufferAttributes:@{(id)kCVPixelBufferPixelFormatTypeKey: @(kCVPixelFormatType_32BGRA),
                                          (id)kCVPixelBufferWidthKey: @(width), (id)kCVPixelBufferHeightKey: @(height)}];
        if (![writer canAddInput:input]) return nullptr;
        [writer addInput:input];

        auto* v = new Video{[writer retain], [input retain], [adaptor retain], width, height};
        v->soundDelay = soundDelay;
        v->queue = dispatch_queue_create("arucobridge.microphone", DISPATCH_QUEUE_SERIAL);

        AVCaptureDevice* device = sound ? [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio] : nil;
        AVCaptureDeviceInput* source = device ? [AVCaptureDeviceInput deviceInputWithDevice:device error:nil] : nil;
        if (source)
        {
            v->session = [[AVCaptureSession alloc] init];
            AVCaptureAudioDataOutput* output = [[[AVCaptureAudioDataOutput alloc] init] autorelease];
            output.audioSettings = SoundFormat();
            ABMicrophone* microphone = [[ABMicrophone alloc] init];
            microphone->video = v;
            v->microphone = microphone;
            [output setSampleBufferDelegate:microphone queue:v->queue];
            if ([v->session canAddInput:source]) [v->session addInput:source];
            if ([v->session canAddOutput:output]) [v->session addOutput:output];
            AVCaptureSession* session = v->session;
            dispatch_async(v->queue, ^{ [session startRunning]; });  // takes a while
        }
        return v;
    }
}

// Adds one RGBA frame taken at `seconds` (any clock; the first frame is time 0). bottomUp = 1 if the bottom row comes first.
// Returns 1, or 0 if the frame was skipped (encoder busy) or the file failed.
int ab_video_write(void* handle, const uint8_t* rgba, int bottomUp, double seconds)
{
    auto* v = (Video*)handle;
    @autoreleasepool {
        double now = CMTimeGetSeconds(CMClockGetTime(CMClockGetHostTimeClock()));
        if (v->writer.status == AVAssetWriterStatusUnknown)
        {
            // A sound track only if the microphone really delivers: the writer would wait for an empty one.
            if (v->heard)
            {
                AVAssetWriterInput* s = [AVAssetWriterInput assetWriterInputWithMediaType:AVMediaTypeAudio outputSettings:@{
                    AVFormatIDKey: @(kAudioFormatMPEG4AAC), AVSampleRateKey: @48000, AVNumberOfChannelsKey: @1, AVEncoderBitRateKey: @128000}];
                s.expectsMediaDataInRealTime = YES;
                if ([v->writer canAddInput:s]) { [v->writer addInput:s]; v->soundInput = [s retain]; }
            }
            dispatch_suspend(v->queue);  // starting the encoder takes ~0.6 s: keep the sound of that time waiting
            BOOL started = [v->writer startWriting];
            if (started) { [v->writer startSessionAtSourceTime:kCMTimeZero]; v->start = seconds; v->startHost = now; }
            dispatch_resume(v->queue);
            if (!started) return 0;
        }
        if (!v->input.readyForMoreMediaData || !v->adaptor.pixelBufferPool) return 0;
        CVPixelBufferRef buffer = nullptr;
        if (CVPixelBufferPoolCreatePixelBuffer(nullptr, v->adaptor.pixelBufferPool, &buffer) != kCVReturnSuccess) return 0;

        // Copy row by row, RGBA -> BGRA.
        CVPixelBufferLockBaseAddress(buffer, 0);
        auto* out = (uint8_t*)CVPixelBufferGetBaseAddress(buffer);
        size_t stride = CVPixelBufferGetBytesPerRow(buffer);
        for (int y = 0; y < v->height; y++)
        {
            const uint8_t* from = rgba + (size_t)(bottomUp ? v->height - 1 - y : y) * v->width * 4;
            uint8_t* to = out + y * stride;
            for (int x = 0; x < v->width * 4; x += 4)
            {
                to[x] = from[x + 2]; to[x + 1] = from[x + 1]; to[x + 2] = from[x]; to[x + 3] = 255;
            }
        }
        CVPixelBufferUnlockBaseAddress(buffer, 0);

        BOOL ok = [v->adaptor appendPixelBuffer:buffer withPresentationTime:CMTimeMakeWithSeconds(seconds - v->start, 90000)];
        CVPixelBufferRelease(buffer);
        if (ok) v->frames++;
        return ok ? 1 : 0;
    }
}

// Finishes the file (waits for the encoder) and frees the handle. Returns the number of frames in it, or -1 if it failed;
// 0 = nothing was written, no file. peak: loudest sound sample (0..1), -1 if the file has no sound.
int ab_video_close(void* handle, float* peak)
{
    auto* v = (Video*)handle;
    int frames = 0;
    @autoreleasepool {
        dispatch_sync(v->queue, ^{ v->startHost = -1; });
        [v->session stopRunning];
        dispatch_sync(v->queue, ^{});  // samples that were still waiting
        if (v->frames > 0)
        {
            [v->input markAsFinished];
            [v->soundInput markAsFinished];
            dispatch_semaphore_t done = dispatch_semaphore_create(0);
            [v->writer finishWritingWithCompletionHandler:^{ dispatch_semaphore_signal(done); }];
            dispatch_semaphore_wait(done, DISPATCH_TIME_FOREVER);
            dispatch_release(done);
            frames = v->writer.status == AVAssetWriterStatusCompleted ? v->frames : -1;
        }
        else if (v->writer.status == AVAssetWriterStatusWriting) [v->writer cancelWriting];
        *peak = v->peak;
        [v->session release]; [v->microphone release]; [v->soundInput release];
        [v->adaptor release]; [v->input release]; [v->writer release];
        dispatch_release(v->queue);
    }
    delete v;
    return frames;
}

}
