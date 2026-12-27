// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// Standalone C++17 contract test. No Bullet world or native bridge is linked.
#include <initializer_list>
#include "../../native/Mmd.Modern.Bullet.SoftBody/mmd_soft_input.h"

template<class Test> void rejects(Test test) {
    try { test(); }
    catch(const std::invalid_argument&) { return; }
    throw std::logic_error("Expected input rejection");
}

int main() {
    using namespace mmd_soft;
    using Limits=std::numeric_limits<float>;
    float points[]={0,0,0,1,-1,0};
    checkPoints(points,2,.25f);
    for(float value:{Limits::quiet_NaN(),Limits::infinity(),-Limits::infinity(),
                     Limits::max(),-Limits::max()}) {
        for(int axis=0;axis<3;axis++) {
            const float previous=points[3+axis];
            points[3+axis]=value;
            rejects([&]{checkPoints(points,2,.25f);});
            points[3+axis]=previous;
        }
    }
    checkMass(1.f);
    checkMass(.5f);
    checkMass(Limits::min());
    for(float value:{0.f,-1.f,Limits::denorm_min(),Limits::infinity(),Limits::quiet_NaN()})
        rejects([&]{checkMass(value);});

    int triangle[]={0,1,2},pin=0,pair[]={2,0};
    checkArrays(nullptr,0,nullptr,0,nullptr,0);
    checkArrays(triangle,3,&pin,1,pair,1);
    rejects([]{checkArrays(nullptr,3,nullptr,0,nullptr,0);});
    rejects([&]{checkArrays(triangle,2,nullptr,0,nullptr,0);});
    rejects([]{checkArrays(nullptr,0,nullptr,1,nullptr,0);});
    rejects([]{checkArrays(nullptr,0,nullptr,0,nullptr,1);});
    rejects([&]{checkArrays(nullptr,0,&pin,-1,nullptr,0);});
    rejects([&]{checkArrays(nullptr,0,nullptr,0,pair,std::numeric_limits<int>::max());});
}
