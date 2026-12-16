# The publisher and the subscriber of this part (Go). Build one of them with:
#   docker build --build-arg PROGRAM=publisher -t lab4-publisher .
FROM golang:1.26 AS build
ARG PROGRAM=subscriber
WORKDIR /src
COPY . .
RUN CGO_ENABLED=0 go build -o /out/client ./${PROGRAM}

FROM gcr.io/distroless/static-debian12
COPY --from=build /out/client /client
ENTRYPOINT ["/client"]
