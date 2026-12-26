// JNI: pl.telmic.audio.OpusCodec <-> libopus 1.6.1
// 48 kHz mono, ramki 20 ms (960 próbek), FEC + DTX, złożoność 5.
#include <jni.h>
#include <opus.h>
#include <cstdint>
#include <vector>

namespace {

constexpr int kSampleRate = 48000;
constexpr int kChannels = 1;
constexpr int kFrameSamples = 960;           // 20 ms @ 48 kHz
constexpr int kMaxPacket = 4000;             // bezpieczny górny limit paczki Opus

} // namespace

extern "C" {

JNIEXPORT jlong JNICALL
Java_pl_telmic_audio_OpusCodec_nativeCreateEncoder(
    JNIEnv* env, jobject thiz, jint sampleRate, jint channels, jint bitrate, jint complexity) {
    int err = 0;
    OpusEncoder* enc = opus_encoder_create(sampleRate, channels, OPUS_APPLICATION_VOIP, &err);
    if (err != OPUS_OK || !enc) return 0;
    opus_encoder_ctl(enc, OPUS_SET_BITRATE(bitrate));
    opus_encoder_ctl(enc, OPUS_SET_COMPLEXITY(complexity));
    opus_encoder_ctl(enc, OPUS_SET_INBAND_FEC(1));
    // DTX enkodera WYŁĄCZONE: ciszę oznaczamy na poziomie pakietów (flaga DTX),
    // własny DTX Opusa ucinał ogony cichych sylab i powodował „pompujące” artefakty.
    opus_encoder_ctl(enc, OPUS_SET_DTX(0));
    opus_encoder_ctl(enc, OPUS_SET_SIGNAL(OPUS_SIGNAL_VOICE));
    opus_encoder_ctl(enc, OPUS_SET_VBR(1));
    return reinterpret_cast<jlong>(enc);
}

JNIEXPORT jlong JNICALL
Java_pl_telmic_audio_OpusCodec_nativeCreateDecoder(
    JNIEnv* env, jobject thiz, jint sampleRate, jint channels) {
    int err = 0;
    OpusDecoder* dec = opus_decoder_create(sampleRate, channels, &err);
    if (err != OPUS_OK || !dec) return 0;
    return reinterpret_cast<jlong>(dec);
}

JNIEXPORT void JNICALL
Java_pl_telmic_audio_OpusCodec_nativeDestroyEncoder(JNIEnv* env, jobject thiz, jlong ptr) {
    if (ptr) opus_encoder_destroy(reinterpret_cast<OpusEncoder*>(ptr));
}

JNIEXPORT void JNICALL
Java_pl_telmic_audio_OpusCodec_nativeDestroyDecoder(JNIEnv* env, jobject thiz, jlong ptr) {
    if (ptr) opus_decoder_destroy(reinterpret_cast<OpusDecoder*>(ptr));
}

JNIEXPORT jbyteArray JNICALL
Java_pl_telmic_audio_OpusCodec_nativeEncode(
    JNIEnv* env, jobject thiz, jlong ptr, jbyteArray pcm, jboolean withFec) {
    auto* enc = reinterpret_cast<OpusEncoder*>(ptr);
    if (!enc || !pcm) return nullptr;
    jsize len = env->GetArrayLength(pcm);
    std::vector<int16_t> in(len / 2);
    env->GetByteArrayRegion(pcm, 0, len, reinterpret_cast<jbyte*>(in.data()));
    std::vector<unsigned char> out(kMaxPacket);
    int n = opus_encode(enc, in.data(), kFrameSamples, out.data(), kMaxPacket);
    if (n < 0) return nullptr;
    jbyteArray result = env->NewByteArray(n);
    env->SetByteArrayRegion(result, 0, n, reinterpret_cast<const jbyte*>(out.data()));
    return result;
}

JNIEXPORT jbyteArray JNICALL
Java_pl_telmic_audio_OpusCodec_nativeDecode(
    JNIEnv* env, jobject thiz, jlong ptr, jbyteArray opus, jboolean lost, jboolean useFec) {
    auto* dec = reinterpret_cast<OpusDecoder*>(ptr);
    if (!dec) return nullptr;
    std::vector<int16_t> out(kFrameSamples);
    int n;
    if (lost) {
        // PLC / FEC: opus_decode z NULL odtwarza ramkę (z FEC, jeśli dostępny).
        n = opus_decode(dec, nullptr, 0, out.data(), kFrameSamples, useFec ? 1 : 0);
    } else {
        if (!opus) return nullptr;
        jsize len = env->GetArrayLength(opus);
        std::vector<unsigned char> in(len);
        env->GetByteArrayRegion(opus, 0, len, reinterpret_cast<jbyte*>(in.data()));
        n = opus_decode(dec, in.data(), len, out.data(), kFrameSamples, 0);
    }
    if (n < 0) {
        // Błąd dekodowania — zwróć ciszę zamiast wywalać strumień.
        std::fill(out.begin(), out.end(), 0);
        n = kFrameSamples;
    }
    jbyteArray result = env->NewByteArray(n * 2);
    env->SetByteArrayRegion(result, 0, n * 2, reinterpret_cast<const jbyte*>(out.data()));
    return result;
}

} // extern "C"
