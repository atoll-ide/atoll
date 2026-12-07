// C++: templates, preprocessor, namespaces, lambdas
#include <iostream>
#include <vector>
#include "sample.h"

#define SQUARE(x) ((x) * (x))

namespace demo {

template <typename T>
T sum(const std::vector<T>& values) {
    T total{};
    for (const auto& v : values) total += v;
    return total;
}

int Shape::area() const noexcept {
    return width_ * height_;
}

} // namespace demo

int main(int argc, char** argv) {
    constexpr double pi = 3.14159;
    auto twice = [](int n) { return n * 2; };
    std::vector<int> numbers{1, 2, 3, 0x10};
    std::cout << "sum = " << demo::sum(numbers) << ", square = " << SQUARE(twice(4)) << std::endl;
    return argc > 1 ? 1 : 0;
}
