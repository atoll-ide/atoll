#pragma once
#include <string>

namespace demo {

/* A simple struct for the highlighting test */
class Shape {
public:
    Shape(int width, int height) : width_(width), height_(height) {}
    virtual ~Shape() = default;
    int area() const noexcept;
    std::string name = "shape";

private:
    int width_;
    int height_;
};

} // namespace demo
