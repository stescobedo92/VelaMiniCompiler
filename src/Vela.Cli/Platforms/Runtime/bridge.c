#include <jni.h>

extern int vela_initial(void);
extern int vela_update(int state, int action);
extern int vela_view(int state, int field);

JNIEXPORT jint JNICALL Java_org_vela_runtime_VelaActivity_initial(JNIEnv *env, jclass type) {
    return vela_initial();
}

JNIEXPORT jint JNICALL Java_org_vela_runtime_VelaActivity_update(JNIEnv *env, jclass type, jint state, jint action) {
    return vela_update(state, action);
}

JNIEXPORT jint JNICALL Java_org_vela_runtime_VelaActivity_view(JNIEnv *env, jclass type, jint state, jint field) {
    return vela_view(state, field);
}
