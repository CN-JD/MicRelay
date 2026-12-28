// 16 kHz mono, one 10 ms Opus packet per call. Only the sender owns an
// encoder and only the receiving thread owns a decoder. No global stream state.
#include <stdint.h>
#include <opus.h>
#define SAMPLES 160
#define MAX_PACKET 1275

#ifdef __ANDROID__
#include <jni.h>

JNIEXPORT jlong JNICALL Java_local_mic_relay_OpusWriter_create(JNIEnv *env, jclass type) {
    int err;
    OpusEncoder *encoder = opus_encoder_create(16000, 1, OPUS_APPLICATION_VOIP, &err);
    if (!encoder) return 0;
    // TCP already provides reliable, ordered delivery. QuietGate handles silence.
    if (opus_encoder_ctl(encoder, OPUS_SET_BITRATE(40000)) ||
        opus_encoder_ctl(encoder, OPUS_SET_COMPLEXITY(4)) ||
        opus_encoder_ctl(encoder, OPUS_SET_SIGNAL(OPUS_SIGNAL_VOICE)) ||
        opus_encoder_ctl(encoder, OPUS_SET_VBR(0))) {
        opus_encoder_destroy(encoder);
        return 0;
    }
    return (jlong)(intptr_t)encoder;
}

JNIEXPORT jint JNICALL Java_local_mic_relay_OpusWriter_encode(
        JNIEnv *env, jclass type, jlong handle, jbyteArray input, jbyteArray output) {
    opus_int16 pcm[SAMPLES];
    unsigned char packet[MAX_PACKET];
    if (!handle || !input || !output ||
        (*env)->GetArrayLength(env, input) != 1 + sizeof(pcm) ||
        (*env)->GetArrayLength(env, output) < 3 + MAX_PACKET) return -1;
    (*env)->GetByteArrayRegion(env, input, 1, sizeof(pcm), (jbyte*)pcm);
    int n = opus_encode((OpusEncoder*)(intptr_t)handle, pcm, SAMPLES, packet, MAX_PACKET);
    if (n > 0) (*env)->SetByteArrayRegion(env, output, 3, n, (jbyte*)packet);
    return n;
}

JNIEXPORT void JNICALL Java_local_mic_relay_OpusWriter_destroy(JNIEnv *env, jclass type, jlong handle) {
    if (handle) opus_encoder_destroy((OpusEncoder*)(intptr_t)handle);
}
#else
__declspec(dllexport) OpusDecoder *relay_create(void) {
    int err;
    return opus_decoder_create(16000, 1, &err);
}
__declspec(dllexport) int relay_decode(OpusDecoder *decoder, const unsigned char *packet,
                                      int bytes, opus_int16 *pcm) {
    if (!decoder || bytes < 1 || bytes > MAX_PACKET ||
        opus_packet_get_nb_samples(packet, bytes, 16000) != SAMPLES) return -1;
    return opus_decode(decoder, packet, bytes, pcm, SAMPLES, 0);
}
__declspec(dllexport) void relay_destroy(OpusDecoder *decoder) {
    if (decoder) opus_decoder_destroy(decoder);
}
#endif
