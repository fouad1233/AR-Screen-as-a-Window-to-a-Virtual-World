// Writes frames into an .mp4 (H.264) with macOS's own encoder. Every frame carries its real time,
// so the video plays at the right speed even if a frame is missing.
#import <AVFoundation/AVFoundation.h>
#include <cstdint>

namespace {
struct Video
{
    AVAssetWriter* writer;
    AVAssetWriterInput* input;
    AVAssetWriterInputPixelBufferAdaptor* adaptor;
    int width, height, frames = 0;
    double start = 0;
};
}

extern "C" {

// Creates the file (an existing one is an error). Returns a handle, or null.
void* ab_video_open(const char* path, int width, int height)
{
    @autoreleasepool {
        NSURL* url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:path]];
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
        if (![writer startWriting]) return nullptr;
        [writer startSessionAtSourceTime:kCMTimeZero];
        return new Video{[writer retain], [input retain], [adaptor retain], width, height};
    }
}

// Adds one RGBA frame taken at `seconds` (any clock; the first frame is time 0). bottomUp = 1 if the bottom row comes first.
// Returns 1, or 0 if the frame was skipped (encoder busy) or the file failed.
int ab_video_write(void* handle, const uint8_t* rgba, int bottomUp, double seconds)
{
    auto* v = (Video*)handle;
    @autoreleasepool {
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

        if (v->frames == 0) v->start = seconds;
        BOOL ok = [v->adaptor appendPixelBuffer:buffer withPresentationTime:CMTimeMakeWithSeconds(seconds - v->start, 90000)];
        CVPixelBufferRelease(buffer);
        if (ok) v->frames++;
        return ok ? 1 : 0;
    }
}

// Finishes the file (waits for the encoder) and frees the handle. Returns the number of frames in it, or -1 if it failed.
int ab_video_close(void* handle)
{
    auto* v = (Video*)handle;
    int frames;
    @autoreleasepool {
        [v->input markAsFinished];
        dispatch_semaphore_t done = dispatch_semaphore_create(0);
        [v->writer finishWritingWithCompletionHandler:^{ dispatch_semaphore_signal(done); }];
        dispatch_semaphore_wait(done, DISPATCH_TIME_FOREVER);
        dispatch_release(done);
        frames = v->writer.status == AVAssetWriterStatusCompleted ? v->frames : -1;
        [v->adaptor release]; [v->input release]; [v->writer release];
    }
    delete v;
    return frames;
}

}
