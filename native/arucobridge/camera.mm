// Camera capture for Unity through OpenCV's AVFoundation backend, on a background
// thread, so Update() never waits for a frame. Replaces Unity's WebCamTexture, which
// got no frames from OBS Virtual Camera (it only offers 1920x1080 @ 60 fps BGRA).
#import <AVFoundation/AVFoundation.h>
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/videoio.hpp>
#include <atomic>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>

namespace {
struct Camera
{
    cv::VideoCapture cap;
    std::thread worker;
    std::mutex lock;
    cv::Mat latest;          // last frame, RGBA, rows top to bottom
    std::atomic<bool> running{true};
    std::atomic<long> frameCount{0};
    long lastRead = 0;
};
}

extern "C" {

// OpenCV index of the first camera whose name contains `name` (OpenCV sorts cameras by
// uniqueID, not the system order), or -1. Writes all names, one per line, into `names`.
int ab_camera_find(const char* name, char* names, int namesSize)
{
    @autoreleasepool {
        NSArray* devices = [[AVCaptureDevice devicesWithMediaType:AVMediaTypeVideo]
            arrayByAddingObjectsFromArray:[AVCaptureDevice devicesWithMediaType:AVMediaTypeMuxed]];
        devices = [devices sortedArrayUsingComparator:^NSComparisonResult(AVCaptureDevice* a, AVCaptureDevice* b) {
            return [a.uniqueID compare:b.uniqueID];
        }];
        std::string all;
        int found = -1;
        for (NSUInteger i = 0; i < devices.count; i++)
        {
            std::string n = [[devices[i] localizedName] UTF8String];
            all += std::to_string(i) + " " + n + "\n";
            if (found < 0 && n.find(name) != std::string::npos) found = (int)i;
        }
        if (names && namesSize > 0) { std::strncpy(names, all.c_str(), namesSize - 1); names[namesSize - 1] = 0; }
        return found;
    }
}

// Opens camera `index` and starts grabbing. Returns a handle, or null if it can't be opened
// (no camera permission for this app, or a bad index: see stderr / the Unity log).
void* ab_camera_open(int index, int width, int height)
{
    auto* cam = new Camera();
    if (!cam->cap.open(index, cv::CAP_AVFOUNDATION)) { delete cam; return nullptr; }
    cam->cap.set(cv::CAP_PROP_FRAME_WIDTH, width);
    cam->cap.set(cv::CAP_PROP_FRAME_HEIGHT, height);
    cam->worker = std::thread([cam] {
        cv::Mat bgr, rgba;
        while (cam->running)
        {
            if (!cam->cap.read(bgr) || bgr.empty()) { std::this_thread::sleep_for(std::chrono::milliseconds(5)); continue; }
            cv::cvtColor(bgr, rgba, cv::COLOR_BGR2RGBA);
            std::lock_guard<std::mutex> g(cam->lock);
            cv::swap(rgba, cam->latest);
            cam->frameCount++;
        }
    });
    return cam;
}

// Size of the latest frame (0 x 0 before the first one).
void ab_camera_size(void* handle, int* width, int* height)
{
    auto* cam = (Camera*)handle;
    std::lock_guard<std::mutex> g(cam->lock);
    *width = cam->latest.cols;
    *height = cam->latest.rows;
}

// Copies the latest frame (RGBA, top row first) if there is one we haven't read yet.
// Returns 1 if `rgba` was filled, 0 if no new frame or the buffer is too small.
int ab_camera_read(void* handle, uint8_t* rgba, int bufferBytes)
{
    auto* cam = (Camera*)handle;
    std::lock_guard<std::mutex> g(cam->lock);
    if (cam->latest.empty() || cam->frameCount == cam->lastRead) return 0;
    size_t bytes = cam->latest.total() * 4;
    if ((size_t)bufferBytes < bytes) return 0;
    std::memcpy(rgba, cam->latest.data, bytes);
    cam->lastRead = cam->frameCount;
    return 1;
}

// Frames grabbed so far (to measure fps).
long ab_camera_frames(void* handle) { return ((Camera*)handle)->frameCount; }

void ab_camera_close(void* handle)
{
    auto* cam = (Camera*)handle;
    cam->running = false;
    if (cam->worker.joinable()) cam->worker.join();
    cam->cap.release();
    delete cam;
}

}
