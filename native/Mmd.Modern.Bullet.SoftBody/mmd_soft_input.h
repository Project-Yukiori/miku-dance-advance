// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
#pragma once
#include <cmath>
#include <limits>
#include <stdexcept>

namespace mmd_soft {
inline void checkArrays(const int* triangles,int indices,const int* pins,int pinCount,
                        const int* anchors,int anchorCount) {
    if(indices<0 || indices%3 || (indices && !triangles) || pinCount<0 || (pinCount && !pins) ||
       anchorCount<0 || anchorCount>std::numeric_limits<int>::max()/2 || (anchorCount && !anchors))
        throw std::invalid_argument("Invalid soft-body arrays");
}

inline void checkMass(float value) {
    if(!std::isfinite(value) || value<=0)
        throw std::invalid_argument("Invalid soft-body mass");
    const float reciprocal=1.f/value;
    if(!std::isfinite(reciprocal) || reciprocal<=0)
        throw std::invalid_argument("Soft-body reciprocal outside float32 range");
}

// The world's sparse SDF indexes voxel coordinates with signed ints.
// This checks input positions, not the results of future simulation steps.
inline void checkPoint(const float* point,float voxelSize) {
    for(int axis=0;axis<3;axis++) {
        const float scaled=point[axis]/voxelSize;
        if(!std::isfinite(scaled) || std::abs(double(scaled))>std::numeric_limits<int>::max())
            throw std::invalid_argument("Soft-body coordinate outside voxel index range");
    }
}

inline void checkPoints(const float* points,int count,float voxelSize) {
    if(!points || count<2 || count>std::numeric_limits<int>::max()/3)
        throw std::invalid_argument("Invalid soft-body points");
    for(int i=0;i<count;i++)checkPoint(points+i*3,voxelSize);
}
}
